using System.IdentityModel.Tokens.Jwt;
using System.IO.Compression;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.Tokens;
using Newtonsoft.Json.Linq;
using Runner.Server.Controllers;
using Runner.Server.Services;

namespace Runner.Server.Tests;

[CollectionDefinition("RunnerServer")]
public class RunnerServerCollection : ICollectionFixture<WebApplicationFactory<Program>>
{
}

[Collection("RunnerServer")]
public class TaskControllerTests
{
    private readonly WebApplicationFactory<Program> _factory;
    private static readonly Guid LocalCheckoutTaskId = Guid.Parse("4f607cc9-4b32-4db5-80bf-08fb9ec188d1");

    public TaskControllerTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task GetTaskArchive_QueryVersionString_ReturnsValidZip()
    {
        var (runId, client) = CreateRunWithLocalCheckoutTask();
        try
        {
            var response = await client.GetAsync($"_apis/v1/tasks/{LocalCheckoutTaskId}?versionString=0.2.0");
            response.EnsureSuccessStatusCode();
            Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);

            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(bytes);

            using var ms = new MemoryStream(bytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            var taskJsonEntry = archive.GetEntry("task.json");
            Assert.NotNull(taskJsonEntry);

            using var reader = new StreamReader(taskJsonEntry!.Open());
            var taskJson = JObject.Parse(await reader.ReadToEndAsync());
            var execution = taskJson["execution"] as JObject;
            Assert.NotNull(execution);
            Assert.NotNull(execution!["Node24"]);
            Assert.NotNull(execution["Node20_1"]);
        }
        finally
        {
            MessageController.WorkflowStates.TryRemove(runId, out _);
        }
    }

    [Fact]
    public async Task GetTaskArchive_PathVersion_ReturnsValidZip()
    {
        var (runId, client) = CreateRunWithLocalCheckoutTask();
        try
        {
            var response = await client.GetAsync($"_apis/v1/tasks/{LocalCheckoutTaskId}/0.2.0");
            response.EnsureSuccessStatusCode();
            Assert.Equal("application/zip", response.Content.Headers.ContentType?.MediaType);

            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.NotEmpty(bytes);

            using var ms = new MemoryStream(bytes);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            Assert.NotNull(archive.GetEntry("task.json"));
        }
        finally
        {
            MessageController.WorkflowStates.TryRemove(runId, out _);
        }
    }

    [Fact]
    public async Task GetTask_WithoutVersionString_ReturnsOk()
    {
        var client = _factory.CreateClient();
        var response = await client.GetAsync($"_apis/v1/tasks/{LocalCheckoutTaskId}");
        response.EnsureSuccessStatusCode();

        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Empty(bytes);
    }

    private (long RunId, HttpClient Client) CreateRunWithLocalCheckoutTask()
    {
        long runId = Random.Shared.NextInt64(100_000, 999_999_999);
        var tasksByNameAndVersion = new Dictionary<string, TaskMetaData>(StringComparer.OrdinalIgnoreCase);
        var zipPath = Path.Join(AppContext.BaseDirectory, "wwwroot", "localcheckoutazure.zip");
        Assert.True(File.Exists(zipPath), $"Expected task archive at {zipPath}");
        TaskMetaData.Load(tasksByNameAndVersion, zipPath);

        Assert.True(MessageController.WorkflowStates.TryAdd(runId, new WorkflowState
        {
            TasksByNameAndVersion = tasksByNameAndVersion
        }));

        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", GetJobAuthToken(runId));
        return (runId, client);
    }

    private static string GetJobAuthToken(long runId)
    {
        var mySecurityKey = new RsaSecurityKey(Startup.AccessTokenParameter);
        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[]
            {
                new Claim("Agent", "job"),
                new Claim("runid", runId.ToString())
            }),
            Expires = DateTime.UtcNow.AddMinutes(10),
            Issuer = "http://githubactionsserver",
            Audience = "http://githubactionsserver",
            SigningCredentials = new SigningCredentials(mySecurityKey, SecurityAlgorithms.RsaSha256)
        };
        var tokenHandler = new JwtSecurityTokenHandler();
        return tokenHandler.WriteToken(tokenHandler.CreateToken(tokenDescriptor));
    }
}
