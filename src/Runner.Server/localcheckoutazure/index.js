const busboy = require("busboy");
const http = require("http");
const https = require("https");
const path = require("path");
const fs = require("fs");
const tasklib = require("azure-pipelines-task-lib/task");

function decodePartName(formname) {
    let decoded = formname || "";
    if (decoded.startsWith("=?utf-8?B?")) {
        let b64 = decoded.slice("=?utf-8?B?".length);
        if (b64.endsWith("?=")) {
            b64 = b64.slice(0, -2);
        }
        decoded = Buffer.from(b64, "base64").toString("utf-8");
    }
    const modeEnd = decoded.indexOf(":");
    if (modeEnd !== -1) {
        return {
            mode: decoded.slice(0, modeEnd),
            relPath: decoded.slice(modeEnd + 1)
        };
    }
    return {
        mode: "644",
        relPath: decoded
    };
}

function cleanDirectoryContents(dirPath) {
    if (!fs.existsSync(dirPath)) {
        return;
    }
    for (const entry of fs.readdirSync(dirPath)) {
        fs.rmSync(path.join(dirPath, entry), { recursive: true, force: true });
    }
}

function restoreSymlinks(symlinks) {
    tasklib.debug("Creating Symlinks");
    let remaining = symlinks;
    while (remaining.length > 0) {
        const delayed = [];
        for (const lnk of remaining) {
            if (fs.existsSync(path.join(path.dirname(lnk.path), lnk.value))) {
                tasklib.debug("path=`" + lnk.path + "` => `" + lnk.value + "`");
                try {
                    fs.symlinkSync(lnk.value, lnk.path);
                } catch {
                    tasklib.warning("Failed to create symlink `" + lnk.path + "` to `" + lnk.value + "`");
                }
            } else {
                tasklib.debug("Delay restoring symlink path=`" + lnk.path + "` => `" + lnk.value + "`");
                delayed.push(lnk);
            }
        }
        if (remaining.length === delayed.length) {
            tasklib.debug("Creating dead Symlinks");
            for (const lnk of remaining) {
                tasklib.debug("path=`" + lnk.path + "` => `" + lnk.value + "`");
                try {
                    fs.symlinkSync(lnk.value, lnk.path);
                } catch {
                    tasklib.warning("Failed to create symlink `" + lnk.path + "` to `" + lnk.value + "`");
                }
            }
            break;
        }
        remaining = delayed;
    }
    tasklib.debug("Finished creating Symlinks");
}

try {
    let submodules = false;
    let nestedSubmodules = false;
    const repository = tasklib.getInput("repository");
    const ref = tasklib.getInput("ref");
    const destpath = tasklib.getInput("path");
    const submodulesInput = tasklib.getInput("submodules");
    if (submodulesInput === "true") {
        submodules = true;
    }
    if (submodulesInput === "recursive") {
        submodules = true;
        nestedSubmodules = true;
    }
    const url =
        tasklib.getEndpointUrlRequired("SYSTEMVSSCONNECTION") +
        "_apis/v1/Message/multipart/" +
        tasklib.getVariable("System.RunId") +
        "?submodules=" +
        (submodules ? "true" : "false") +
        "&nestedSubmodules=" +
        (nestedSubmodules ? "true" : "false") +
        (repository && ref ? "&repositoryAndRef=" + encodeURIComponent(repository + "@" + ref) : "");
    tasklib.debug(url);

    const dest = destpath ? path.resolve(process.cwd(), destpath) : process.cwd();
    const clean = tasklib.getInput("clean");
    if (clean === undefined || clean === "" || clean === "true") {
        console.log("Clean folder: " + dest);
        cleanDirectoryContents(dest);
    }
    fs.mkdirSync(dest, { recursive: true });
    console.log("Copying Repository to " + dest);

    const req = (url.startsWith("https://") ? https.get : http.get)(url, res => {
        if (res.statusCode !== 200) {
            tasklib.warning("No files found to copy to " + dest);
            res.resume();
            return;
        }

        const bb = busboy({
            headers: res.headers,
            limits: {
                fileSize: Infinity,
                files: Infinity,
                fields: Infinity
            }
        });

        let fileCount = 0;
        let pendingWrites = 0;
        let bbClosed = false;
        let failed = false;
        const symlinks = [];

        function fail(err) {
            if (failed) {
                return;
            }
            failed = true;
            tasklib.setResult(tasklib.TaskResult.Failed, err && err.message ? err.message : String(err));
            process.exit(1);
        }

        function maybeFinalize() {
            if (!bbClosed || pendingWrites > 0 || failed) {
                return;
            }
            if (fileCount === 0 && symlinks.length === 0) {
                tasklib.warning("No files found to copy to " + dest);
                return;
            }
            restoreSymlinks(symlinks);
        }

        bb.on("file", (formname, fileStream) => {
            const { mode, relPath } = decodePartName(formname);
            const targetPath = path.join(dest, relPath);
            fs.mkdirSync(path.dirname(targetPath), { recursive: true });
            fileCount++;
            pendingWrites++;

            const ws = fs.createWriteStream(targetPath);
            fileStream.on("error", fail);
            ws.on("error", fail);
            ws.on("close", () => {
                try {
                    fs.chmodSync(targetPath, parseInt(mode, 8));
                } catch {
                    tasklib.warning("Failed to set mode of `" + targetPath + "` to " + mode);
                }
                tasklib.debug(relPath + ", mode=" + mode + " => " + targetPath);
                pendingWrites--;
                maybeFinalize();
            });
            fileStream.pipe(ws);
        });

        bb.on("field", (formname, value) => {
            const { mode, relPath } = decodePartName(formname);
            if (mode === "lnk") {
                try {
                    const linkPath = path.join(dest, relPath);
                    fs.mkdirSync(path.dirname(linkPath), { recursive: true });
                    symlinks.push({ path: linkPath, value: value });
                } catch {
                    tasklib.warning("Failed to create directory for symlink `" + path.join(dest, relPath) + "` to `" + value + "`");
                }
            } else {
                tasklib.warning("Expected mode lnk, ignore entry `" + relPath + "`");
            }
            tasklib.debug(relPath + ", mode=" + mode + " => " + value);
        });

        bb.on("close", () => {
            bbClosed = true;
            maybeFinalize();
        });

        bb.on("error", fail);
        res.on("error", fail);
        res.pipe(bb);
    });

    req.on("error", err => {
        tasklib.setResult(tasklib.TaskResult.Failed, err.message);
        process.exit(1);
    });
} catch (error) {
    tasklib.setResult(tasklib.TaskResult.Failed, error.message);
    process.exit(1);
}
