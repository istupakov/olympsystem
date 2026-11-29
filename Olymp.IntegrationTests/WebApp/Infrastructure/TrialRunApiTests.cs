using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;

using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

using Olymp.Checker;
using Olymp.Checker.Checkers;
using Olymp.Checker.Services;
using Olymp.Domain;
using Olymp.Domain.Models;
using Olymp.IntegrationTests.Services.Checkers;
using Olymp.IntegrationTests.WebApp.Shared;
using Olymp.Tests.Shared;
using Olymp.WebApp.Api;
using Olymp.WebApp.Components;
using Olymp.WebApp.Services.Checker;

using Xunit;

namespace Olymp.IntegrationTests.WebApp.Infrastructure;

public class TrialRunApiTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private const string ApiKey = "test-trial-run-key";
    private const string Source = "edited diagnostic source";
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private WebApplicationFactory<App> Server(ICheckerManager? manager = null, string? key = ApiKey) => factory.WithWebHostBuilder(builder =>
    {
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["TrialRunApi:ApiKey"] = key,
            ["RunnerApi:ApiKey"] = "test-runner-key"
        }));
        if (manager is not null) builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICheckerManager>();
            services.AddSingleton(manager);
        });
    });

    private static HttpClient Client(WebApplicationFactory<App> server)
    {
        var client = server.CreateClient(new() { BaseAddress = new("https://localhost"), AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Authorization = new("Bearer", ApiKey);
        return client;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer wrong")]
    [InlineData("Bearer test-runner-key")]
    [InlineData(ApiKey)]
    public async Task RequiresSeparateBearerKeyWithoutLoginRedirect(string? header)
    {
        await using var server = Server();
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization = null;
        if (header is not null) client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", header);
        using var response = await client.GetAsync("/api/compilers", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public async Task ValidSiteCookieDoesNotAuthorizeApi()
    {
        var user = await factory.AddUserAsync();
        await using var server = Server();
        using var client = Client(server);
        client.DefaultRequestHeaders.Authorization = null;
        using var login = await WebAppFactory.PostFormAsync(client, "/Account/Login?ReturnUrl=%2Ftest%2Fauth", "login", new()
        {
            ["Input.Login"] = user.UserName!,
            ["Input.Password"] = WebAppFactory.Password
        });
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        using var site = await client.GetAsync("/test/auth", Token);
        Assert.Equal(HttpStatusCode.OK, site.StatusCode);
        using var api = await client.GetAsync("/api/compilers", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, api.StatusCode);
        Assert.Null(api.Headers.Location);
    }

    [Fact]
    public async Task MissingKeyDisablesApiAndTrialKeyCannotAuthenticateRunner()
    {
        await using var disabled = Server(key: "");
        using var client = Client(disabled);
        using var response = await client.GetAsync("/api/compilers", Token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        await using var enabled = Server();
        using var other = Client(enabled);
        other.DefaultRequestHeaders.Authorization = null;
        other.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", ApiKey);
        using var rpc = await other.PostAsync("/runner.Runner/Connect", new ByteArrayContent([]), Token);
        Assert.Equal(HttpStatusCode.Unauthorized, rpc.StatusCode);
    }

    [Fact]
    public async Task ListsOnlyActiveMatchingCompilersAndReportsDisconnects()
    {
        var setup = await SetupAsync();
        await using var server = Server(setup.Manager);
        using var client = Client(server);
        var compilers = await client.GetFromJsonAsync<TrialCompiler[]>("/api/compilers", Token);
        var compiler = Assert.Single(compilers!);
        Assert.Equal(setup.Compiler.Id, compiler.Id);
        Assert.Equal(setup.Compiler.Description, compiler.Name);
        setup.Manager.Connected.Clear();
        Assert.Empty((await client.GetFromJsonAsync<TrialCompiler[]>("/api/compilers", Token))!);
        using var unavailable = await client.PostAsJsonAsync($"/api/problems/{setup.Problem.Id}/run", new TrialRunRequest(compiler.Id, Source), Token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode);
        Assert.Equal("application/problem+json", unavailable.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunsAllActiveTestsWithTaskLimitsWithoutWritingSubmissions(bool slow)
    {
        var setup = await SetupAsync(slow: slow);
        await using var server = Server(setup.Manager);
        using var client = Client(server);
        int before = setup.Runner.Requests.Count;
        using var response = await client.PostAsJsonAsync($"/api/problems/{setup.Problem.Id}/run", new TrialRunRequest(setup.Compiler.Id, Source), Token);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<TrialRunResult>(Token);
        Assert.Equal([1, 5], result!.Tests);
        Assert.Equal(slow ? 5 : 2, result.TimeLimitSeconds);
        Assert.Equal(64, result.MemoryLimitMiB);
        Assert.Equal(2, result.Result.StatusCode);
        Assert.Equal(50, result.Result.Score);
        Assert.Equal("20;30", result.Result.TestResults);
        Assert.Equal(Source, Encoding.UTF8.GetString(setup.Runner.CompilationSource!));
        var runs = setup.Runner.Requests.Skip(before).Where(r => r.Command == "run").ToArray();
        Assert.Equal(2, runs.Length);
        Assert.Equal(["first", "last"], runs.Select(r => Encoding.UTF8.GetString(r.Stdin.Span)));
        Assert.All(runs, r => Assert.Equal(TimeSpan.FromSeconds(slow ? 5 : 2), r.ResourceLimits.UserTime));
        await AssertUnchangedAsync(setup);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ValidatorUsesInputsAndRejectsNonCppCompiler(bool cpp)
    {
        var setup = await SetupAsync(cpp: cpp);
        await using var server = Server(setup.Manager);
        using var client = Client(server);
        int before = setup.Runner.Requests.Count;
        using var response = await client.PostAsJsonAsync($"/api/problems/{setup.Problem.Id}/validate", new TrialRunRequest(setup.Compiler.Id, Source), Token);
        Assert.Equal(cpp ? HttpStatusCode.OK : HttpStatusCode.BadRequest, response.StatusCode);
        if (cpp)
        {
            var result = await response.Content.ReadFromJsonAsync<ValidatorResult>(Token);
            Assert.True(result!.Compiled);
            Assert.Equal([1, 5], result.Tests.Select(t => t.Number));
            Assert.All(result.Tests, t => Assert.True(t.IsValid));
            Assert.Contains(setup.Runner.Requests.Skip(before).SelectMany(r => r.Files), f => f.Filename == "testlib.h");
        }
        else Assert.Equal(before, setup.Runner.Requests.Count);
        await AssertUnchangedAsync(setup);
    }

    [Theory]
    [InlineData("{", "Development")]
    [InlineData("{", "Production")]
    [InlineData("{\"compilerId\":1}", "Development")]
    [InlineData("{\"compilerId\":1,\"source\":\"short\"}", "Development")]
    public async Task InvalidJsonOrSourceReturnsBadRequest(string json, string environment)
    {
        await using var server = Server();
        await using var configured = server.WithWebHostBuilder(builder => builder.UseEnvironment(environment));
        using var client = Client(configured);
        using var response = await client.PostAsync("/api/problems/2147483647/run", new StringContent(json, Encoding.UTF8, "application/json"), Token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task UnknownTaskAndDisabledCompilerAndNoTestsReturnErrorsBeforeRunning()
    {
        var setup = await SetupAsync();
        await using var server = Server(setup.Manager);
        using var client = Client(server);
        int before = setup.Runner.Requests.Count;
        using var missing = await client.PostAsJsonAsync("/api/problems/2147483647/run", new TrialRunRequest(setup.Compiler.Id, Source), Token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        await db.Compilators.Where(c => c.Id == setup.Compiler.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, false), Token);
        using var inactive = await client.PostAsJsonAsync($"/api/problems/{setup.Problem.Id}/run", new TrialRunRequest(setup.Compiler.Id, Source), Token);
        Assert.Equal(HttpStatusCode.BadRequest, inactive.StatusCode);
        await db.Compilators.Where(c => c.Id == setup.Compiler.Id).ExecuteUpdateAsync(s => s.SetProperty(c => c.IsActive, true), Token);
        await db.Tests.Where(t => t.ProblemId == setup.Problem.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.IsActive, false), Token);
        using var noTests = await client.PostAsJsonAsync($"/api/problems/{setup.Problem.Id}/run", new TrialRunRequest(setup.Compiler.Id, Source), Token);
        Assert.Equal(HttpStatusCode.BadRequest, noTests.StatusCode);
        Assert.Equal(before, setup.Runner.Requests.Count);
    }

    [Fact]
    public async Task DisconnectCancelsRunnerWithoutSavingResults()
    {
        var setup = await SetupAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        setup.Runner.BeforeCompile = async token => { started.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); };
        await using var server = Server(setup.Manager);
        using var client = Client(server);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var request = client.PostAsJsonAsync($"/api/problems/{setup.Problem.Id}/run", new TrialRunRequest(setup.Compiler.Id, Source), cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await request);
        await AssertUnchangedAsync(setup);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnexpectedFailureUsesProductionErrorPage(bool serviceCreationFails)
    {
        var setup = await SetupAsync();
        setup.Runner.BeforeCompile = _ => throw new InvalidOperationException("private diagnostic");
        await using var server = Server(setup.Manager);
        await using var production = server.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            if (serviceCreationFails) builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<TrialRunService>();
                services.AddScoped<TrialRunService>(_ => throw new InvalidOperationException("private diagnostic"));
            });
        });
        using var client = Client(production);
        using var response = await client.PostAsJsonAsync($"/api/problems/{setup.Problem.Id}/run", new TrialRunRequest(setup.Compiler.Id, Source), Token);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("private diagnostic", await response.Content.ReadAsStringAsync(Token));
        await AssertUnchangedAsync(setup);
    }

    private sealed record Setup(Problem Problem, Compilator Compiler, int SubmissionId,
        CheckerTestData.TestRunner Runner, CheckerTestData.PageManager Manager);

    private async Task<Setup> SetupAsync(bool cpp = false, bool slow = false)
    {
        var author = await factory.AddUserAsync();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        var problem = TestEntities.CreateProblem(TestEntities.CreateContest("API hidden archive", DateTimeOffset.UtcNow.AddYears(-2), DateTimeOffset.UtcNow.AddYears(-2).AddHours(1)));
        problem.IsActive = false;
        problem.Contest.IsHidden = true;
        problem.TimeLimit = 2; problem.SlowTimeLimit = 5; problem.MemoryLimit = 64;
        foreach (var (number, input, active, score) in new[] { (1, "first", true, 20), (3, "inactive", false, 10), (5, "last", true, 30) })
            problem.Tests.Add(new() { Problem = problem, Number = number, Input = Encoding.UTF8.GetBytes(input), Output = "ok"u8.ToArray(), IsActive = active, IsOpen = false, Score = score });
        var config = new CheckerTestData.TestConfiguration { Name = Guid.NewGuid().ToString("N"), Language = cpp ? "C++" : "C", UseSlowTimeLimit = slow };
        var compiler = TestEntities.CreateCompilator();
        compiler.Name = config.Name; compiler.Description = config.FullName; compiler.Language = config.Language;
        compiler.CommandLine = config.CompileCommand; compiler.ConfigName = config.ConfigName; compiler.SourceExtension = config.SourceExtension;
        var original = TestEntities.CreateSubmission(author, problem, compiler, DateTimeOffset.UtcNow, "original source"u8.ToArray());
        original.User = null!; original.StatusCode = 2;
        db.Submissions.Add(original);
        var inactive = new Compilator
        {
            Name = compiler.Name,
            Description = compiler.Description,
            Language = compiler.Language,
            CommandLine = compiler.CommandLine,
            ConfigName = compiler.ConfigName,
            SourceExtension = compiler.SourceExtension,
            IsActive = false,
            Submissions = []
        };
        var unmatched = TestEntities.CreateCompilator(); unmatched.Name = Guid.NewGuid().ToString("N");
        db.Compilators.AddRange(inactive, unmatched);
        await db.SaveChangesAsync(Token);
        var runner = new CheckerTestData.TestRunner();
        var checker = new CheckerService(runner, [config], [new CheckerTestData.SelfTest { Language = config.Language }], [new TestChecker(problem.CheckerId)]);
        await checker.LoadCompilators(Token);
        Assert.True(await checker.RunSelfTests(Token));
        return new(problem, compiler, original.Id, runner, new(checker));
    }

    private async Task AssertUnchangedAsync(Setup setup)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OlympContext>();
        var original = await db.Submissions.AsNoTracking().Include(s => s.CheckResults).SingleAsync(s => s.Id == setup.SubmissionId, Token);
        Assert.Equal("original source", original.Text);
        Assert.Equal(2, original.StatusCode);
        Assert.Empty(original.CheckResults);
        Assert.Equal(1, await db.Submissions.CountAsync(s => s.ProblemId == setup.Problem.Id, Token));
    }

    private sealed class TestChecker(int id) : ISimpleChecker
    {
        public int Id => id;
        public CheckerResultStatus Check(string input, string expected, string actual) => new LegacyChecker().Check(input, expected, actual);
    }
}
