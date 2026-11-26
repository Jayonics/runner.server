using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using GitHub.Runner.Common;
using GitHub.Runner.Sdk;
using System.Net.Mime;
using System.Linq;
using GitHub.DistributedTask.ObjectTemplating;
using GitHub.Runner.Worker;
using Newtonsoft.Json.Linq;

namespace Runner.Client
{
    public class ExternalToolHelper {
        public static string GetHostArch() {
            switch(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture) {
                case System.Runtime.InteropServices.Architecture.X86:
                    return "386";
                case System.Runtime.InteropServices.Architecture.X64:
                    return "amd64";
                case System.Runtime.InteropServices.Architecture.Arm:
                    return "arm";
                case System.Runtime.InteropServices.Architecture.Arm64:
                    return "arm64";
                default:
                    return "unsupported";
            }
        }

        public static string GetHostOS() {
            if(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Linux)) {
                return "linux";
            } else if(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.Windows)) {
                return "windows";
            } else if(System.Runtime.InteropServices.RuntimeInformation.IsOSPlatform(System.Runtime.InteropServices.OSPlatform.OSX)) {
                return "osx";
            }
            return "unsupported";
        }

        private static string runnerOfficialUrl(string runner_URL, string runner12_VERSION, string os, string arch, string suffix) {
            return $"{runner_URL}/v{runner12_VERSION}/runner-v{runner12_VERSION}-{os}-{arch}.{suffix}";
        }

        private static async Task DownloadTool(Program.Parameters parameters, string link, string destDirectory, CancellationToken token, string tarextraopts = "", bool unwrap = false) {
            Console.WriteLine($"Downloading from {link} to {destDirectory}");
            string tempDirectory = Path.Combine(GitHub.Runner.Sdk.GharunUtil.GetLocalStorage(), "temp" + System.Guid.NewGuid().ToString());
            var stagingDirectory = Path.Combine(tempDirectory, "_staging");
            var stagingDirectory2 = Path.Combine(tempDirectory, "_staging2");
            try {
                Directory.CreateDirectory(stagingDirectory);
                Directory.CreateDirectory(stagingDirectory2);
                Directory.CreateDirectory(destDirectory);
                string archiveName = "";
                {
                    var lastSlash = link.LastIndexOf('/');
                    if(lastSlash != -1) {
                        archiveName = link.Substring(lastSlash + 1);
                    }
                }
                string archiveFile = "";

                using (var httpClientHandler = new HttpClientHandler())
                {
                    httpClientHandler.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                    httpClientHandler.AllowAutoRedirect = true;
                    httpClientHandler.MaxAutomaticRedirections = 10;
                    using (var httpClient = new HttpClient(httpClientHandler))
                    {
                        using (var response = await httpClient.GetAsync(link, HttpCompletionOption.ResponseHeadersRead, token))
                        {
                            response.EnsureSuccessStatusCode();
                            if(response.Headers.TryGetValues("Content-Disposition", out var values)) {
                                Console.WriteLine(string.Join("; ", values));
                                var content = new ContentDisposition(string.Join("; ", values));
                                var lastSlash = content.FileName?.LastIndexOfAny(new[]{'/', '\\'});
                                if(lastSlash.HasValue) {
                                    if(lastSlash != -1) {
                                        archiveName = content.FileName.Substring(lastSlash.Value  + 1);
                                    } else {
                                        archiveName = content.FileName;
                                    }
                                }
                            }
                            archiveFile = Path.Combine(tempDirectory, archiveName);
                            var contentLength = response.Content.Headers.ContentLength;
                            using (FileStream fs = new FileStream(archiveFile, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 4096, useAsync: true))
                            using (var result = await response.Content.ReadAsStreamAsync())
                            {
                                bool finished = false;
                                var progress = (new Func<Task>(async () => {
                                    try {
                                        while(!finished) {
                                            await Task.Delay(1000, token);
                                            Console.WriteLine(contentLength == null ? $"Downloaded {fs.Position / 1024 / 1024} MB" : $"Downloaded {fs.Position / 1024 / 1024}/{contentLength / 1024 / 1024} MB");
                                        }
                                    } catch {

                                    }
                                }))();
                                await result.CopyToAsync(fs, 4096, token);
                                finished = true;
                                await fs.FlushAsync(token);
                                await progress;
                            }
                        }
                    }
                }

                if(archiveName.ToLower().EndsWith(".zip")) {
                    ZipFile.ExtractToDirectory(archiveFile, stagingDirectory);
                } else if (archiveName.ToLower().EndsWith(".tar.gz")) {
                    string tar = WhichUtil.Which("tar", require: true);

                    // tar -xzf
                    using (var processInvoker = new ProcessInvoker(new Program.TraceWriter(parameters)))
                    {
                        processInvoker.OutputDataReceived += new EventHandler<ProcessDataReceivedEventArgs>((sender, args) =>
                        {
                            if (!string.IsNullOrEmpty(args.Data))
                            {
                                Console.WriteLine(args.Data);
                            }
                        });

                        processInvoker.ErrorDataReceived += new EventHandler<ProcessDataReceivedEventArgs>((sender, args) =>
                        {
                            if (!string.IsNullOrEmpty(args.Data))
                            {
                                Console.WriteLine(args.Data);
                            }
                        });

                        int exitCode = await processInvoker.ExecuteAsync(stagingDirectory, tar, $"-xzf \"{archiveFile}\"{tarextraopts}", null, CancellationToken.None);
                        if (exitCode != 0)
                        {
                            throw new NotSupportedException($"Can't use 'tar -xzf' extract archive file: {archiveFile}. return code: {exitCode}.");
                        }
                    }
                } else {
                    File.Move(archiveFile, Path.Combine(destDirectory, archiveName));
                    return;
                }

                if(unwrap) {
                    var subDirectories = new DirectoryInfo(stagingDirectory).GetDirectories();
                    if (subDirectories.Length != 1)
                    {
                        throw new InvalidOperationException($"'{archiveFile}' contains '{subDirectories.Length}' directories");
                    }
                    else
                    {
                        Console.WriteLine($"Unwrap '{subDirectories[0].Name}' to '{destDirectory}'");
                        IOUtil.MoveDirectory(subDirectories[0].FullName, destDirectory, stagingDirectory2, CancellationToken.None);
                    }
                } else {
                    IOUtil.MoveDirectory(stagingDirectory, destDirectory, stagingDirectory2, CancellationToken.None); 
                }
            } finally {
                IOUtil.DeleteDirectory(tempDirectory, CancellationToken.None);
            }
        }
        internal const string DefaultAzpAgentPackage = "vsts-agent";
        internal const string PipelinesAzpAgentPackage = "pipelines-agent";
        internal const int DefaultAzpAgentMajorVersion = 5;
        internal const string DefaultAzpAgentFallbackVersion = "5.283.0";
        private static readonly TimeSpan DefaultVersionCacheTtl = TimeSpan.FromHours(24);
        private static readonly HashSet<string> PipelinesAgentSupportedPlatforms = new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
            "windows/amd64",
            "windows/arm64",
            "linux/amd64",
            "linux/arm64",
            "osx/amd64",
            "osx/arm64"
        };

        internal static string NormalizeAzpAgentPackage(string package) {
            if(string.IsNullOrWhiteSpace(package) || string.Equals(package, DefaultAzpAgentPackage, StringComparison.OrdinalIgnoreCase)) {
                return DefaultAzpAgentPackage;
            }
            if(string.Equals(package, PipelinesAzpAgentPackage, StringComparison.OrdinalIgnoreCase)) {
                return PipelinesAzpAgentPackage;
            }
            throw new ArgumentException($"Invalid Azure Pipelines agent package '{package}'. Expected '{DefaultAzpAgentPackage}' or '{PipelinesAzpAgentPackage}'.", nameof(package));
        }

        internal static void ValidateAzpPackagePlatform(string package, string platform) {
            if(string.Equals(package, PipelinesAzpAgentPackage, StringComparison.OrdinalIgnoreCase) && !PipelinesAgentSupportedPlatforms.Contains(platform)) {
                throw new NotSupportedException($"Azure Pipelines agent package '{PipelinesAzpAgentPackage}' is not published for platform '{platform}' (Node 24 is unavailable on win-x86, linux-arm, and linux-musl). Use '--azp-agent-package {DefaultAzpAgentPackage}' (or omit the option) instead.");
            }
        }

        internal static bool TryParseStableAgentVersion(string rawTag, out Version version) {
            version = null;
            if(string.IsNullOrWhiteSpace(rawTag)) {
                return false;
            }
            var trimmed = rawTag.Trim().TrimStart('v', 'V');
            if(trimmed.Contains('-') || trimmed.Contains('+')) {
                return false;
            }
            if(Version.TryParse(trimmed, out var parsed) && parsed.Major >= 0 && parsed.Minor >= 0 && parsed.Build >= 0 && parsed.Revision == -1) {
                version = parsed;
                return true;
            }
            return false;
        }

        internal static async Task<string> ResolveLatestAzureAgentVersionAsync(Program.Parameters parameters, bool forceRefresh, CancellationToken token) {
            TryParseStableAgentVersion(DefaultAzpAgentFallbackVersion, out var fallbackVersion);
            var ttl = DefaultVersionCacheTtl;
            if(double.TryParse(Environment.GetEnvironmentVariable("RUNNER_CLIENT_AZP_VERSION_CACHE_HOURS"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var cacheHours) && cacheHours >= 0) {
                ttl = TimeSpan.FromHours(cacheHours);
            }
            var azagentDir = Path.Combine(GharunUtil.GetLocalStorage(), "azagent");
            var cacheFile = Path.Combine(azagentDir, $"latest-v{DefaultAzpAgentMajorVersion}.json");
            Version cachedVersion = null;
            DateTime checkedAtUtc = DateTime.MinValue;
            try {
                if(File.Exists(cacheFile)) {
                    var cachedObj = JObject.Parse(File.ReadAllText(cacheFile));
                    if(TryParseStableAgentVersion(cachedObj["version"]?.Value<string>(), out var parsedCached) && parsedCached.Major == DefaultAzpAgentMajorVersion && (fallbackVersion == null || parsedCached >= fallbackVersion)) {
                        cachedVersion = parsedCached;
                        if(DateTime.TryParse(cachedObj["checkedAtUtc"]?.Value<string>(), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var parsedDate)) {
                            checkedAtUtc = parsedDate;
                        }
                    }
                }
            } catch {
            }

            if(!forceRefresh && cachedVersion != null && checkedAtUtc != DateTime.MinValue && (DateTime.UtcNow - checkedAtUtc) < ttl) {
                return cachedVersion.ToString(3);
            }

            void WriteCache(string resolvedVersion) {
                try {
                    Directory.CreateDirectory(azagentDir);
                    var payload = new JObject {
                        ["version"] = resolvedVersion,
                        ["checkedAtUtc"] = DateTime.UtcNow.ToString("O")
                    };
                    File.WriteAllText(cacheFile, payload.ToString());
                } catch {
                }
            }

            try {
                using(var apiClient = new HttpClient { Timeout = TimeSpan.FromSeconds(15) }) {
                    apiClient.DefaultRequestHeaders.UserAgent.ParseAdd("Runner.Client");
                    apiClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                    var ghToken = Environment.GetEnvironmentVariable("GITHUB_TOKEN") ?? Environment.GetEnvironmentVariable("GH_TOKEN");
                    if(!string.IsNullOrWhiteSpace(ghToken)) {
                        apiClient.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ghToken.Trim());
                    }
                    using(var apiResp = await apiClient.GetAsync("https://api.github.com/repos/microsoft/azure-pipelines-agent/releases?per_page=30", token)) {
                        if(apiResp.IsSuccessStatusCode) {
                            var releases = JArray.Parse(await apiResp.Content.ReadAsStringAsync(token));
                            Version best = null;
                            foreach(var release in releases) {
                                if(release["draft"]?.Value<bool>() == true || release["prerelease"]?.Value<bool>() == true) {
                                    continue;
                                }
                                var tagName = release["tag_name"]?.Value<string>();
                                if(TryParseStableAgentVersion(tagName, out var ver) && ver.Major == DefaultAzpAgentMajorVersion && (best == null || ver > best)) {
                                    best = ver;
                                }
                            }
                            if(best != null && (fallbackVersion == null || best >= fallbackVersion)) {
                                var resolved = best.ToString(3);
                                WriteCache(resolved);
                                return resolved;
                            }
                        }
                    }
                }
            } catch(OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch {
            }

            try {
                using(var redirectHandler = new HttpClientHandler { AllowAutoRedirect = false })
                using(var redirectClient = new HttpClient(redirectHandler) { Timeout = TimeSpan.FromSeconds(10) }) {
                    redirectClient.DefaultRequestHeaders.UserAgent.ParseAdd("Runner.Client");
                    using(var resp = await redirectClient.GetAsync("https://github.com/microsoft/azure-pipelines-agent/releases/latest", HttpCompletionOption.ResponseHeadersRead, token)) {
                        if((int)resp.StatusCode >= 300 && (int)resp.StatusCode < 400 && resp.Headers.Location != null) {
                            var location = resp.Headers.Location.ToString().TrimEnd('/');
                            var tag = location.Substring(location.LastIndexOf('/') + 1);
                            if(TryParseStableAgentVersion(tag, out var latestVer) && latestVer.Major == DefaultAzpAgentMajorVersion && (fallbackVersion == null || latestVer >= fallbackVersion)) {
                                var resolved = latestVer.ToString(3);
                                WriteCache(resolved);
                                return resolved;
                            }
                        }
                    }
                }
            } catch(OperationCanceledException) when (token.IsCancellationRequested) {
                throw;
            } catch {
            }

            if(cachedVersion != null) {
                var staleVersion = cachedVersion.ToString(3);
                Console.Error.WriteLine($"Warning: Failed to query latest Azure Pipelines v{DefaultAzpAgentMajorVersion} agent release; using cached version {staleVersion}");
                return staleVersion;
            }

            try {
                if(Directory.Exists(azagentDir)) {
                    var pkg = NormalizeAzpAgentPackage(parameters?.AzpAgentPackage);
                    var pkgPrefix = pkg == DefaultAzpAgentPackage ? "" : $"{pkg}-";
                    var exeExt = GetHostOS() == "windows" ? ".exe" : "";
                    Version localBest = null;
                    foreach(var dir in Directory.EnumerateDirectories(azagentDir)) {
                        var dirName = Path.GetFileName(dir);
                        if(pkg == DefaultAzpAgentPackage) {
                            if(dirName.StartsWith($"{PipelinesAzpAgentPackage}-", StringComparison.OrdinalIgnoreCase)) {
                                continue;
                            }
                        } else {
                            if(!dirName.StartsWith(pkgPrefix, StringComparison.OrdinalIgnoreCase)) {
                                continue;
                            }
                            dirName = dirName.Substring(pkgPrefix.Length);
                        }
                        if(TryParseStableAgentVersion(dirName, out var localVer) && localVer.Major == DefaultAzpAgentMajorVersion && (fallbackVersion == null || localVer >= fallbackVersion) && File.Exists(Path.Combine(dir, "bin", $"Agent.Listener{exeExt}")) && (localBest == null || localVer > localBest)) {
                            localBest = localVer;
                        }
                    }
                    if(localBest != null) {
                        var localResolved = localBest.ToString(3);
                        Console.Error.WriteLine($"Warning: Failed to query latest Azure Pipelines v{DefaultAzpAgentMajorVersion} agent release; using local cached version {localResolved}");
                        return localResolved;
                    }
                }
            } catch {
            }

            Console.Error.WriteLine($"Warning: Failed to query latest Azure Pipelines v{DefaultAzpAgentMajorVersion} agent release; falling back to {DefaultAzpAgentFallbackVersion}");
            return DefaultAzpAgentFallbackVersion;
        }

        internal static async Task<string> GetAgent(Program.Parameters parameters, string name, string version, CancellationToken token) {
            // Allow versions like v3.0.0 and not only 3.0.0
            version = version.TrimStart('v', 'V');
            var azagent = name == "azagent";
            var externalsPath = Path.Join(GharunUtil.GetLocalStorage());
            var os = GetHostOS();
            var arch = GetHostArch();
            if(System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier.Contains("musl") || System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier.Contains("alpine")) {
                os += "-musl";
            }
            string platform = os + "/" + arch;
            var exeExtension = os == "windows" ? ".exe" : "";
            var prefix = azagent ? "Agent" : "Runner";
            var azpPackage = DefaultAzpAgentPackage;
            if(azagent) {
                azpPackage = NormalizeAzpAgentPackage(parameters?.AzpAgentPackage);
                ValidateAzpPackagePlatform(azpPackage, platform);
            }
            var cacheDirName = azagent && azpPackage != DefaultAzpAgentPackage ? $"{azpPackage}-{version}" : version;
            string agentDir = Path.Combine(externalsPath, name, cacheDirName);
            string file = Path.Combine(agentDir, "bin", $"{prefix}.Listener{exeExtension}");
            if(!File.Exists(file)) {
                Console.WriteLine($"{file} executable not found locally");
                Func<string, string, string> AURL = azagent ? (a, ext) => $"https://download.agent.dev.azure.com/agent/{version}/{azpPackage}-{a}-{version}.{ext}" : (a, ext) => $"https://github.com/actions/runner/releases/download/v{version}/actions-runner-{a}-{version}.{ext}";
                var _tools = new Dictionary<string, Func<string, Task>> {
                    { "windows/386", dest => DownloadTool(parameters, AURL("win-x86", "zip"), dest, token, unwrap: false)},
                    { "windows/amd64", dest => DownloadTool(parameters, AURL("win-x64", "zip"), dest, token, unwrap: false)},
                    { "windows/arm64", dest => DownloadTool(parameters, AURL("win-arm64", "zip"), dest, token, unwrap: false)},
                    { "linux/amd64", dest => DownloadTool(parameters, AURL("linux-x64", "tar.gz"), dest, token, unwrap: false)},
                    { "linux/arm", dest => DownloadTool(parameters, AURL("linux-arm", "tar.gz"), dest, token, unwrap: false)},
                    { "linux/arm64", dest => DownloadTool(parameters, AURL("linux-arm64", "tar.gz"), dest, token, unwrap: false)},
                    { "linux-musl/amd64", dest => DownloadTool(parameters, AURL("linux-musl-x64", "tar.gz"), dest, token, unwrap: false)},
                    { "linux-musl/arm64", dest => DownloadTool(parameters, AURL("linux-musl-arm64", "tar.gz"), dest, token, unwrap: false)},
                    { "osx/amd64", dest => DownloadTool(parameters, AURL("osx-x64", "tar.gz"), dest, token, unwrap: false)},
                    { "osx/arm64", dest => DownloadTool(parameters, AURL("osx-arm64", "tar.gz"), dest, token, unwrap: false)},
                };
                if(_tools.TryGetValue(platform, out Func<string, Task> download)) {
                    await download(agentDir);
                    if(!File.Exists(file)) {
                        throw new Exception("runner executable, not found after download");
                    }
                    Console.WriteLine("runner executable downloaded, continue workflow");
                } else {
                    throw new Exception("Failed to get runner executable, use --runner-path to use an external runner");
                }
            }
            return file;
        }
    }
}