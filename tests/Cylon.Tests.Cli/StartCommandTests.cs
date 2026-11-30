using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Cylon.Application.Contracts.Knowledge;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Cylon.Cli;
using Microsoft.Data.Sqlite;

namespace Cylon.Tests.Cli;

public sealed partial class StartCommandTests : IDisposable
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Direct_api_launch_discovers_Git_independently_of_database_location(bool insideRepository)
    {
        var directory = Directory.CreateTempSubdirectory("cylon-direct-api-").FullName;
        var main = Path.Combine(directory, "main");
        var workingDirectory = Path.Combine(directory, "project");
        if (insideRepository)
        {
            CreateRepository(main);
            var linked = Path.Combine(directory, "linked");
            RunGit(main, "worktree", "add", "--quiet", "-b", "linked", linked);
            workingDirectory = Path.Combine(linked, "src", "Cylon.Api");
        }
        Directory.CreateDirectory(workingDirectory);
        var addressFile = Path.Combine(directory, "api.address");
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            ArgumentList = { Path.Combine(AppContext.BaseDirectory, "api", "Cylon.Api.dll") }
        };
        start.Environment.Remove("Cylon__Api__WorkspaceRoot");
        start.Environment["Cylon__Api__AddressFile"] = addressFile;
        start.Environment["Cylon__Api__DatabasePath"] = insideRepository ? "Data/work-items.sqlite" : Path.Combine(directory, "custom.sqlite");
        start.Environment["Cylon__Knowledge__EnableEmbeddingWorker"] = "false";
        start.Environment["urls"] = "http://127.0.0.1:0";
        using var process = Process.Start(start)!;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            while (!File.Exists(addressFile) && !process.HasExited)
                await Task.Delay(50, timeout.Token);
            using var client = new HttpClient { BaseAddress = new Uri(await File.ReadAllTextAsync(addressFile, timeout.Token)) };
            using var discovery = await client.GetAsync("/api/workspaces/main", timeout.Token);
            if (insideRepository)
            {
                var id = (await discovery.Content.ReadFromJsonAsync<KnowledgeWorkspaceIdentity>(timeout.Token))!.Id;
                Assert.NotEqual(Guid.Empty, id);
                client.DefaultRequestHeaders.Add(KnowledgeWorkspaceIdentity.Header, id.ToString());
                using var documents = await client.GetAsync("/api/knowledge/documents", timeout.Token);
                Assert.Equal(HttpStatusCode.OK, documents.StatusCode);
            }
            else
            {
                Assert.Equal(HttpStatusCode.NotFound, discovery.StatusCode);
                using var plans = await client.GetAsync("/api/plans", timeout.Token);
                Assert.Equal(HttpStatusCode.OK, plans.StatusCode);
            }
        }
        finally
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_FromLinkedWorktree_ReusesCentralApi()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        var linkedWorktree = Path.Combine(testDirectory, "linked");
        CreateRepository(repository);
        try
        {
            RunGit(repository, "worktree", "add", "--quiet", linkedWorktree, "--detach");

            var firstResult = RunCli(repository);
            var secondResult = RunCli(linkedWorktree);
            var firstState = ReadState(repository);
            var secondState = ReadState(repository);

            Assert.True(firstResult.ExitCode == 0, firstResult.Error);
            Assert.True(secondResult.ExitCode == 0, secondResult.Error);
            Assert.Equal(firstState.Address, secondState.Address);
            Assert.Equal(firstState.ProcessId, secondState.ProcessId);
            Assert.False(Directory.Exists(Path.Combine(repository, ".cylon")));
            Assert.False(Directory.Exists(Path.Combine(linkedWorktree, ".cylon")));
            await AssertHealthyAsync(firstState);
            await AssertProjectApiAvailableAsync(firstState);
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task RepositoryLifecycle_PreservesLegacyConfigurationAndDoesNotProvisionActors()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        var linkedWorktree = Path.Combine(testDirectory, "linked");
        CreateRepository(repository);
        const string repositoryConfig = """
            {
              "Cylon:Api:BrowserActorId": "11111111-1111-4111-8111-111111111111",
              "Cylon:Api:AgentActorId": "22222222-2222-4222-8222-222222222222",
              "user": { "theme": "dark" }
            }
            """;
        try
        {
            RunGit(repository, "worktree", "add", "--quiet", linkedWorktree, "--detach");
            Directory.CreateDirectory(Path.Combine(repository, ".cylon"));
            var configPath = Path.Combine(repository, ".cylon", "config.json");
            File.WriteAllText(configPath, repositoryConfig);

            var init = RunCli(repository, command: "init");
            Assert.Equal(0, init.ExitCode);
            Assert.Equal(repositoryConfig, File.ReadAllText(configPath));

            var projectId = Guid.Parse(init.Output.Split('\t')[0]);
            var start = RunCli(linkedWorktree);
            Assert.Equal(0, start.ExitCode);
            var state = ReadState(repository);
            await AssertHealthyAsync(state);
            using (var client = new HttpClient())
            {
                using var unauthorized = await client.GetAsync(
                    new Uri(new Uri(state.Address), "/_cylon/health"));
                Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
            }
            Assert.Equal(repositoryConfig, File.ReadAllText(configPath));

            var status = RunCli(linkedWorktree, command: "status");
            Assert.Equal(0, status.ExitCode);
            Assert.Contains(state.Address, status.Output);
            Assert.Equal(repositoryConfig, File.ReadAllText(configPath));

            using (var projectClient = new HttpClient { BaseAddress = new Uri(state.Address) })
            {
                projectClient.DefaultRequestHeaders.Add("X-Cylon-Project", projectId.ToString("D"));
                Assert.Equal(HttpStatusCode.OK, (await projectClient.GetAsync("/api/work-items")).StatusCode);
            }
            var stop = RunCli(repository, command: "stop");
            Assert.Equal(0, stop.ExitCode);
            Assert.Equal(repositoryConfig, File.ReadAllText(configPath));
            Assert.False(Directory.Exists(Path.Combine(linkedWorktree, ".cylon")));

            using var connection = new SqliteConnection(
                $"Data Source={Path.Combine(_hostControlDirectory, "api", "work-items.sqlite.projects", projectId + ".sqlite")};Pooling=False");
            connection.Open();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM work_actors";
            Assert.Equal(0L, query.ExecuteScalar());
            query.CommandText = "SELECT COUNT(*) FROM audit_entries";
            Assert.Equal(0L, query.ExecuteScalar());
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_DoesNotProvisionDefaultHuman()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var init = RunCli(repository, command: "init");
            Assert.Equal(0, init.ExitCode);
            var projectId = Guid.Parse(init.Output.Split('\t')[0]);
            var start = RunCli(repository);
            Assert.Equal(0, start.ExitCode);

            using var client = new HttpClient();
            var address = ReadAddress(start.Output);
            using var openApiResponse = await client.GetAsync(new Uri(address, "/openapi/v1.json"));
            Assert.Equal(HttpStatusCode.OK, openApiResponse.StatusCode);
            using var openApi = await JsonDocument.ParseAsync(await openApiResponse.Content.ReadAsStreamAsync());
            Assert.True(openApi.RootElement.GetProperty("paths")
                .TryGetProperty("/api/work-actors/{id}", out _));

            client.DefaultRequestHeaders.Add("X-Cylon-Project", projectId.ToString("D"));
            using var response = await client.GetAsync(new Uri(address, "/api/work-items"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var connection = new SqliteConnection(
                $"Data Source={Path.Combine(_hostControlDirectory, "api", "work-items.sqlite.projects", projectId + ".sqlite")};Pooling=False");
            connection.Open();
            using var query = connection.CreateCommand();
            query.CommandText = "SELECT COUNT(*) FROM work_actors";
            Assert.Equal(0L, query.ExecuteScalar());
            query.CommandText = "SELECT COUNT(*) FROM audit_entries";
            Assert.Equal(0L, query.ExecuteScalar());
        }
        finally
        {
            RunCli(repository, command: "stop");
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Fresh_host_reuses_healthy_api_when_process_id_is_unavailable()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        ApiState? originalState = null;
        try
        {
            var firstResult = RunCli(repository);
            var firstState = ReadState(repository);
            originalState = firstState;
            await AssertHealthyAsync(firstState);
            if (OperatingSystem.IsLinux())
            {
                using var current = Process.GetCurrentProcess();
                using var api = Process.GetProcessById(firstState.ProcessId);
                Assert.NotEqual(current.SessionId, api.SessionId);
            }

            using (var process = Process.GetProcessById(firstState.ProcessId))
                Assert.Equal(firstState.ProcessStartTime, GetProcessStartTime(process));
            WriteState(repository, firstState with { ProcessId = int.MaxValue }, firstState.Address);
            var hostPid = int.Parse(File.ReadAllText(Path.Combine(_hostControlDirectory, "host-pid")));
            using (var host = Process.GetProcessById(hostPid))
            {
                host.Kill();
                await host.WaitForExitAsync();
            }
            var secondResult = RunCli(repository);
            var secondState = ReadState(repository);

            Assert.True(firstResult.ExitCode == 0, firstResult.Error);
            Assert.True(secondResult.ExitCode == 0, secondResult.Error);
            Assert.Equal(int.MaxValue, secondState.ProcessId);
            Assert.Equal(firstState.ProcessStartTime, secondState.ProcessStartTime);
            Assert.Equal(firstState.Address, secondState.Address);
            await AssertHealthyAsync(secondState);
        }
        finally
        {
            if (originalState is not null && File.Exists(GetStatePath(repository)))
                WriteState(repository, originalState, originalState.Address);

            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_WhenLiveStateIsPending_RecoversAddressAndReusesProcess()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        ApiState? originalState = null;
        try
        {
            var firstResult = RunCli(repository);
            var state = ReadState(repository);
            originalState = state;
            Assert.True(firstResult.ExitCode == 0, firstResult.Error);

            var startupAddressFile = $"api-startup-{Guid.NewGuid():N}.address";
            File.WriteAllText(Path.Combine(_hostControlDirectory, "api", startupAddressFile), state.Address);
            WritePendingState(repository, state, address: null, startupAddressFile: startupAddressFile);

            var retryResult = RunCli(repository);
            var recoveredState = ReadState(repository);

            Assert.True(retryResult.ExitCode == 0, retryResult.Error);
            Assert.Contains(state.Address, retryResult.Output);
            Assert.Equal(state.ProcessId, recoveredState.ProcessId);
            Assert.Equal(state.ProcessStartTime, recoveredState.ProcessStartTime);
            Assert.Equal(state.Address, recoveredState.Address);
            Assert.False(File.Exists(Path.Combine(_hostControlDirectory, "api", startupAddressFile)));
            await AssertHealthyAsync(recoveredState);
        }
        finally
        {
            if (originalState is not null && File.Exists(GetStatePath(repository)))
            {
                var currentState = ReadState(repository);
                if (currentState.Address is null)
                    WritePendingState(repository, originalState, address: originalState.Address, startupAddressFile: null);
            }

            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_WhenPendingStateCannotBePublished_GracefullyStopsVerifiedChild()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");
        try
        {
            Directory.CreateDirectory(GetStatePath(repository));

            var result = RunCli(repository);

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Could not record the Cylon API process identity", result.Error);
            await WaitForApiProcessesToExitAsync(databasePath);
            Assert.True(
                FindApiProcessesForDatabase(databasePath).Count == 0,
                $"The API remained live after startup failure. CLI error: {result.Error}");
            Assert.Empty(Directory.GetFiles(Path.Combine(_hostControlDirectory, "api"), "api-startup-*"));
        }
        finally
        {
            await StopApiForDatabaseAsync(databasePath);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void ReadLinuxProcessStartTime_WhenProcEntryIsGone_ReturnsNoIdentity()
    {
        if (!OperatingSystem.IsLinux())
            return;

        Assert.Null(ApiStarter.ReadLinuxProcessStartTime(int.MaxValue));
    }

    [Fact]
    public async Task Start_InSeparateRepositories_UsesOneCentralApi()
    {
        var testDirectory = CreateTestDirectory();
        var firstRepository = Path.Combine(testDirectory, "first");
        var secondRepository = Path.Combine(testDirectory, "second");
        CreateRepository(firstRepository);
        CreateRepository(secondRepository);
        try
        {
            var firstResult = RunCli(firstRepository);
            var secondResult = RunCli(secondRepository);
            var firstState = ReadState(firstRepository);
            var secondState = ReadState(secondRepository);

            Assert.Equal(0, firstResult.ExitCode);
            Assert.Equal(0, secondResult.ExitCode);
            Assert.Equal(firstState.Address, secondState.Address);
            Assert.Equal(firstState.ProcessId, secondState.ProcessId);
            Assert.False(Directory.Exists(Path.Combine(firstRepository, ".cylon")));
            Assert.False(Directory.Exists(Path.Combine(secondRepository, ".cylon")));
            await AssertHealthyAsync(firstState);
            await AssertHealthyAsync(secondState);
        }
        finally
        {
            await StopApiIfOwnedAsync(firstRepository);
            await StopApiIfOwnedAsync(secondRepository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_IgnoresInvalidRepositoryDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var databasePath = Path.Combine(repository, ".cylon", "work-items.sqlite");
            Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
            var original = Encoding.UTF8.GetBytes("not an SQLite database");
            File.WriteAllBytes(databasePath, original);

            var result = RunCli(repository);

            Assert.Equal(0, result.ExitCode);
            Assert.True(File.Exists(GetStatePath(repository)));
            Assert.Equal(original, File.ReadAllBytes(databasePath));
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_WhenApiStartupFails_ReportsCauseAndCleansState()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var result = RunCli(repository, new Dictionary<string, string?>
            {
                ["Kestrel__Endpoints__Rejected__Url"] = "http://127.0.0.1:0"
            });

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("Kestrel endpoint overrides are not allowed", result.Error);
            Assert.False(File.Exists(GetStatePath(repository)));
            Assert.Empty(Directory.GetFiles(Path.Combine(_hostControlDirectory, "api"), "api-startup-*"));
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Start_ConcurrentCallsForOneRepository_PublishOneHealthyProcess()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var results = await Task.WhenAll(
                Task.Run(() => RunCli(repository)),
                Task.Run(() => RunCli(repository)));
            var state = ReadState(repository);

            Assert.All(results, result => Assert.True(result.ExitCode == 0, result.Error));
            Assert.All(results, result => Assert.Contains(state.Address, result.Output));
            await AssertHealthyAsync(state);
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Status_UninitializedRepository_ReportsHostWithoutCreatingDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var result = RunCli(repository, new Dictionary<string, string?>
                { ["CYLON_HOME"] = Path.Combine(testDirectory, "host") }, command: "status");

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("host is not running", result.Output, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(repository, ".cylon")));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Status_AfterInitialization_ReportsTheCentralApi()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var initResult = RunCli(repository, command: "init");
            var statusResult = RunCli(repository, command: "status");

            Assert.Equal(0, initResult.ExitCode);
            Assert.Equal(0, statusResult.ExitCode);
            Assert.Contains("API is running", statusResult.Output, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(repository, ".cylon")));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Status_LiveHealthyApi_ReportsAddress()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        ApiState? originalState = null;
        try
        {
            var startResult = RunCli(repository);
            var state = ReadState(repository);
            originalState = state;
            var statusResult = RunCli(repository, command: "status");

            Assert.Equal(0, startResult.ExitCode);
            Assert.Equal(0, statusResult.ExitCode);
            Assert.Contains(state.Address, statusResult.Output);
            await AssertHealthyAsync(state);
        }
        finally
        {
            if (originalState is not null && File.Exists(GetStatePath(repository)))
                WriteState(repository, originalState, originalState.Address);

            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Status_ExitedApi_ReportsHostAndRecovers()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var startResult = RunCli(repository);
            Assert.Equal(0, startResult.ExitCode);
            var originalPid = ReadState(repository).ProcessId;
            await StopApiIfOwnedAsync(repository);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (true)
            {
                var statusResult = RunCli(repository, command: "status");
                Assert.Equal(0, statusResult.ExitCode);
                if (statusResult.Output.Contains("API is running") && File.Exists(GetStatePath(repository)))
                {
                    try { if (ReadState(repository).ProcessId != originalPid) break; }
                    catch (JsonException) { }
                }
                await Task.Delay(100, timeout.Token);
            }
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Status_LiveApiWithoutHealthyEndpoint_ReportsUnavailableAndPreservesState()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        ApiState? originalState = null;
        try
        {
            var startResult = RunCli(repository);
            var state = ReadState(repository);
            originalState = state;
            Assert.Equal(0, startResult.ExitCode);
            WriteState(repository, state, "http://127.0.0.1:1/");
            var stateContents = File.ReadAllText(GetStatePath(repository));

            var statusResult = RunCli(repository, command: "status");

            Assert.Equal(0, statusResult.ExitCode);
            Assert.Contains("API is unavailable", statusResult.Output, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(stateContents, File.ReadAllText(GetStatePath(repository)));
            await AssertHealthyAsync(state);
        }
        finally
        {
            if (originalState is not null && File.Exists(GetStatePath(repository)))
                WriteState(repository, originalState, originalState.Address);

            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Stop_UninitializedRepository_ReportsHostWithoutCreatingDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var result = RunCli(repository, new Dictionary<string, string?>
                { ["CYLON_HOME"] = Path.Combine(testDirectory, "host") }, command: "stop");

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("host is not running", result.Output, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(Path.Combine(repository, ".cylon")));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Stop_AfterInitialization_PreservesCentralDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var initResult = RunCli(repository, command: "init");
            var stopResult = RunCli(repository, command: "stop");

            Assert.Equal(0, initResult.ExitCode);
            Assert.Equal(0, stopResult.ExitCode);
            Assert.Contains("stopped", stopResult.Output, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(Path.Combine(_hostControlDirectory, "api", "work-items.sqlite")));
        }
        finally
        {
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_LiveHealthyApi_GracefullyStopsProcessAndPreservesDatabase()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        try
        {
            var startResult = RunCli(repository);
            var state = ReadState(repository);
            using var apiProcess = Process.GetProcessById(state.ProcessId);

            var stopResult = RunCli(repository, command: "stop");

            Assert.Equal(0, startResult.ExitCode);
            Assert.Equal(0, stopResult.ExitCode);
            Assert.True(apiProcess.WaitForExit(10_000), "The API did not exit after graceful shutdown.");
            Assert.False(File.Exists(GetStatePath(repository)));
            Assert.True(File.Exists(Path.Combine(_hostControlDirectory, "api", "work-items.sqlite")));
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_FromLinkedWorktree_StopsSharedApi()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        var linkedWorktree = Path.Combine(testDirectory, "linked");
        CreateRepository(repository);
        try
        {
            RunGit(repository, "worktree", "add", "--quiet", linkedWorktree, "--detach");
            var startResult = RunCli(repository);
            var state = ReadState(repository);
            using var apiProcess = Process.GetProcessById(state.ProcessId);

            var stopResult = RunCli(linkedWorktree, command: "stop");

            Assert.Equal(0, startResult.ExitCode);
            Assert.Equal(0, stopResult.ExitCode);
            Assert.False(File.Exists(GetStatePath(repository)));
            Assert.True(File.Exists(Path.Combine(_hostControlDirectory, "api", "work-items.sqlite")));
            Assert.False(Directory.Exists(Path.Combine(linkedWorktree, ".cylon")));
            Assert.True(apiProcess.WaitForExit(10_000), "The shared API did not exit.");
        }
        finally
        {
            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Stop_ChangedProcessStartTime_RejectsReplacementWithoutTouchingOtherProcess()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        string? originalState = null;
        try
        {
            Assert.Equal(0, RunCli(repository, command: "init").ExitCode);
            originalState = File.ReadAllText(GetStatePath(repository));
            using var unrelatedProcess = Process.GetCurrentProcess();
            var originalStartTime = GetProcessStartTime(unrelatedProcess);
            var changedStartTime = GetChangedProcessStartTime(originalStartTime);
            WriteState(repository, new ApiState(
                unrelatedProcess.Id,
                changedStartTime,
                "http://127.0.0.1:1/",
                new string('a', 64)),
                "http://127.0.0.1:1/");

            var result = RunCli(repository, command: "stop");

            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("could not stop", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(GetStatePath(repository)));
            Assert.False(unrelatedProcess.HasExited);
        }
        finally
        {
            if (originalState is not null && File.Exists(GetStatePath(repository)))
                File.WriteAllText(GetStatePath(repository), originalState);
            RunCli(repository, command: "stop");
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_LiveProcessWithoutTokenHealth_ReportsErrorAndPreservesState()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        ApiState? originalState = null;
        try
        {
            var startResult = RunCli(repository);
            var state = ReadState(repository);
            originalState = state;
            Assert.Equal(0, startResult.ExitCode);
            WriteState(repository, state with { ControlToken = new string('a', 64) }, state.Address);
            var stateContents = File.ReadAllText(GetStatePath(repository));

            var stopResult = RunCli(repository, command: "stop");

            Assert.NotEqual(0, stopResult.ExitCode);
            Assert.Contains("health", stopResult.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(stateContents, File.ReadAllText(GetStatePath(repository)));
            await AssertHealthyAsync(state);
        }
        finally
        {
            if (originalState is not null && File.Exists(GetStatePath(repository)))
                WriteState(repository, originalState, originalState.Address);

            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_LiveProcessWithoutHealthyEndpoint_ReportsErrorAndPreservesState()
    {
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        ApiState? originalState = null;
        try
        {
            var startResult = RunCli(repository);
            var state = ReadState(repository);
            originalState = state;
            Assert.Equal(0, startResult.ExitCode);
            WriteState(repository, state, "http://127.0.0.1:1/");
            var stateContents = File.ReadAllText(GetStatePath(repository));

            var stopResult = RunCli(repository, command: "stop");

            Assert.NotEqual(0, stopResult.ExitCode);
            Assert.Contains("health", stopResult.Error, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(stateContents, File.ReadAllText(GetStatePath(repository)));
            await AssertHealthyAsync(state);
        }
        finally
        {
            if (originalState is not null && File.Exists(GetStatePath(repository)))
                WriteState(repository, originalState, originalState.Address);

            await StopApiIfOwnedAsync(repository);
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Stop_WhenShutdownDoesNotExitProcess_ReportsTimeoutAndPreservesState()
    {
        if (!OperatingSystem.IsLinux()) return;
        var testDirectory = CreateTestDirectory();
        var repository = Path.Combine(testDirectory, "repository");
        CreateRepository(repository);
        var release = Path.Combine(testDirectory, "ready");
        File.WriteAllText(release, "ready");
        var wrapper = Path.Combine(testDirectory, "fake-api");
        File.WriteAllText(wrapper, $"#!/bin/sh\nexport CYLON_TEST_FAKE_RELEASE='{release}'\nexec dotnet '{HostLifecycleTests.ProbePath}' --fake-api-no-stop\n");
        File.SetUnixFileMode(wrapper, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Process? api = null;
        try
        {
            var start = RunCli(repository, new Dictionary<string, string?> { ["CYLON_TEST_HOST_API_RUNTIME"] = wrapper });
            Assert.True(start.ExitCode == 0, start.Error);
            var state = ReadState(repository);
            api = Process.GetProcessById(state.ProcessId);
            var result = RunCli(repository, command: "stop");
            Assert.NotEqual(0, result.ExitCode);
            Assert.Contains("could not stop", result.Error, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(GetStatePath(repository)));
            Assert.False(api.HasExited);
        }
        finally
        {
            if (api is not null && !api.HasExited) { api.Kill(); await api.WaitForExitAsync(); }
            api?.Dispose();
            RunCli(repository, command: "stop");
            Directory.Delete(testDirectory, recursive: true);
        }
    }

    private static string CreateTestDirectory()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "cli-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CreateRepository(string path)
    {
        Directory.CreateDirectory(path);
        RunGit(path, "init", "--quiet");
        RunGit(path, "config", "user.email", "cli-tests@example.invalid");
        RunGit(path, "config", "user.name", "CLI Tests");
        File.WriteAllText(Path.Combine(path, ".gitignore"), "bin/\n");
        RunGit(path, "add", ".gitignore");
        RunGit(path, "commit", "--allow-empty", "--quiet", "-m", "initial commit");
    }

    private readonly string _hostControlDirectory = Path.Combine(Path.GetTempPath(),
        "cylon-cli-start-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_hostControlDirectory))
            return;

        var stop = RunCli(Path.GetTempPath(), command: "stop");
        Assert.True(stop.ExitCode == 0, stop.Error);
        Directory.Delete(_hostControlDirectory, recursive: true);
    }

    private (int ExitCode, string Output, string Error) RunCli(
        string workingDirectory,
        IReadOnlyDictionary<string, string?>? environment = null,
        string command = "start")
    {
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add(HostLifecycleTests.ProbePath);
        foreach (var part in command.Split(' ')) startInfo.ArgumentList.Add(part);
        startInfo.Environment["CYLON_TEST_USER_CONTROL"] = _hostControlDirectory;
        startInfo.Environment["CYLON_HOME"] = _hostControlDirectory;
        if (environment is not null)
            foreach (var (key, value) in environment)
                startInfo.Environment[key] = value;

        using var process = Process.Start(startInfo)!;
        process.StandardInput.Close();
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        return (
            process.ExitCode,
            outputTask.GetAwaiter().GetResult(),
            errorTask.GetAwaiter().GetResult());
    }

    private string GetStatePath(string repository) =>
        Path.Combine(_hostControlDirectory, "api", "api-state.json");

    private static Uri ReadAddress(string output)
    {
        const string marker = "at '";
        var start = output.IndexOf(marker, StringComparison.Ordinal);
        var end = start < 0 ? -1 : output.IndexOf('\'', start + marker.Length);
        if (start < 0 || end < 0)
            throw new InvalidOperationException("The CLI did not report an API address.");

        return new Uri(output[(start + marker.Length)..end], UriKind.Absolute);
    }

    private ApiState ReadState(string repository)
    {
        using var state = JsonDocument.Parse(File.ReadAllText(GetStatePath(repository)));
        var root = state.RootElement;
        return new ApiState(
            root.GetProperty("processId").GetInt32(),
            root.GetProperty("processStartTime").GetString()!,
            root.GetProperty("address").GetString()!,
            root.GetProperty("controlToken").GetString()!,
            root.TryGetProperty("processNamespace", out var processNamespace)
                ? processNamespace.GetString()
                : null);
    }

    private void WritePendingState(
        string repository,
        ApiState state,
        string? address,
        string? startupAddressFile)
    {
        File.WriteAllText(GetStatePath(repository), JsonSerializer.Serialize(new
        {
            processId = state.ProcessId,
            processStartTime = state.ProcessStartTime,
            address,
            controlToken = state.ControlToken,
            startupAddressFile,
            processNamespace = state.ProcessNamespace
        }));
    }

    private void WriteState(string repository, ApiState state, string address) =>
        File.WriteAllText(GetStatePath(repository), JsonSerializer.Serialize(new
        {
            processId = state.ProcessId,
            processStartTime = state.ProcessStartTime,
            address,
            controlToken = state.ControlToken,
            processNamespace = state.ProcessNamespace
        }));

    private static string GetChangedProcessStartTime(string processStartTime)
    {
        var separator = processStartTime.IndexOf(':');
        var startTime = long.Parse(processStartTime[(separator + 1)..]);
        return $"{processStartTime[..separator]}:{startTime + 1}";
    }

    private static int GetFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<IReadOnlyList<string>> ServeStopControlRequestsAsync(
        HttpListener listener,
        string controlToken)
    {
        var paths = new List<string>();
        for (var index = 0; index < 2; index++)
        {
            var context = await listener.GetContextAsync();
            var path = context.Request.Url?.AbsolutePath ?? string.Empty;
            paths.Add(path);
            var hasToken = context.Request.Headers["X-Cylon-Control-Token"] == controlToken;
            var validRequest = path switch
            {
                "/_cylon/health" => hasToken
                    && context.Request.Headers["X-Cylon-Client"] is null,
                "/_cylon/shutdown" => hasToken
                    && context.Request.HttpMethod == "POST"
                    && context.Request.Headers["X-Cylon-Client"] is null
                    && context.Request.ContentType?.StartsWith(
                        "application/json",
                        StringComparison.OrdinalIgnoreCase) == true,
                _ => false
            };
            context.Response.StatusCode = validRequest
                ? path == "/_cylon/health" ? (int)HttpStatusCode.OK : (int)HttpStatusCode.Accepted
                : (int)HttpStatusCode.BadRequest;
            context.Response.Close();
        }

        return paths;
    }

    private static IReadOnlyList<int> FindApiProcessesForDatabase(string databasePath) =>
        Directory.GetDirectories("/proc")
            .Select(path => Path.GetFileName(path))
            .Where(name => int.TryParse(name, out _))
            .Select(int.Parse)
            .Where(processId =>
            {
                try
                {
                    var environment = File.ReadAllBytes($"/proc/{processId}/environ");
                    return Encoding.UTF8.GetString(environment)
                        .Split('\0')
                        .Contains($"Cylon__Api__DatabasePath={databasePath}", StringComparer.Ordinal);
                }
                catch (IOException)
                {
                    return false;
                }
                catch (UnauthorizedAccessException)
                {
                    return false;
                }
            })
            .ToArray();

    private static async Task StopApiForDatabaseAsync(string databasePath)
    {
        if (!OperatingSystem.IsLinux())
            return;

        foreach (var processId in FindApiProcessesForDatabase(databasePath))
        {
            string[] environment;
            string startTime;
            try
            {
                environment = Encoding.UTF8.GetString(File.ReadAllBytes($"/proc/{processId}/environ"))
                    .Split('\0');
                startTime = ApiStarter.ReadLinuxProcessStartTime(processId)!;
            }
            catch (IOException)
            {
                continue;
            }

            var controlToken = environment
                .Single(value => value.StartsWith("Cylon__Api__ControlToken=", StringComparison.Ordinal))
                ["Cylon__Api__ControlToken=".Length..];
            var addressFile = environment
                .Single(value => value.StartsWith("Cylon__Api__AddressFile=", StringComparison.Ordinal))
                ["Cylon__Api__AddressFile=".Length..];
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (!File.Exists(addressFile) && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            if (!File.Exists(addressFile)
                || ApiStarter.ReadLinuxProcessStartTime(processId) != startTime)
                continue;

            var address = File.ReadAllText(addressFile).Trim();
            using var client = new HttpClient();
            client.DefaultRequestHeaders.Add("X-Cylon-Control-Token", controlToken);
            using var health = await client.GetAsync(new Uri(new Uri(address), "/_cylon/health"));
            if (health.StatusCode != HttpStatusCode.OK)
                continue;

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(address), "/_cylon/shutdown"))
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            using var response = await client.SendAsync(request);
            if (response.StatusCode != HttpStatusCode.Accepted)
                continue;

            using var process = Process.GetProcessById(processId);
            if (ApiStarter.ReadLinuxProcessStartTime(processId) != startTime)
                continue;

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static async Task WaitForApiProcessesToExitAsync(string databasePath)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (FindApiProcessesForDatabase(databasePath).Count > 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);
    }

    private static async Task AssertHealthyAsync(ApiState state)
    {
        using var client = CreateControlClient(state);
        using var response = await client.GetAsync(new Uri(new Uri(state.Address), "/_cylon/health"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task AssertProjectApiAvailableAsync(ApiState state)
    {
        using var client = new HttpClient();
        using var response = await client.GetAsync(new Uri(new Uri(state.Address), "/api/projects"));
        Assert.True(
            response.StatusCode == HttpStatusCode.OK,
            $"Project API returned {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    private async Task StopApiIfOwnedAsync(string repository)
    {
        var statePath = GetStatePath(repository);
        if (!File.Exists(statePath))
            return;

        var state = ReadState(repository);
        if (string.IsNullOrEmpty(state.Address)) return;
        Process process;
        try
        {
            process = Process.GetProcessById(state.ProcessId);
        }
        catch (ArgumentException)
        {
            return;
        }

        using (process)
        {
            if (process.HasExited || GetProcessStartTime(process) != state.ProcessStartTime)
                return;

            using var client = CreateControlClient(state);
            using var health = await client.GetAsync(new Uri(new Uri(state.Address), "/_cylon/health"));
            if (health.StatusCode != HttpStatusCode.OK)
                throw new InvalidOperationException("The test API process failed token-verified health.");

            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(state.Address), "/_cylon/shutdown"))
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            };
            using var shutdown = await client.SendAsync(request);
            if (shutdown.StatusCode != HttpStatusCode.Accepted)
                throw new InvalidOperationException("The test API process rejected graceful shutdown.");

            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    private static HttpClient CreateControlClient(ApiState state)
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.Add("X-Cylon-Control-Token", state.ControlToken);
        return client;
    }

    private static string GetProcessStartTime(Process process)
    {
        if (OperatingSystem.IsLinux())
        {
            var stat = File.ReadAllText($"/proc/{process.Id}/stat");
            var closingParenthesis = stat.LastIndexOf(')');
            var fields = stat[(closingParenthesis + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return $"linux:{fields[19]}";
        }

        return $"windows:{process.StartTime.ToUniversalTime().Ticks}";
    }

    private static void RunGit(string repository, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = repository,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)!;
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        var error = errorTask.GetAwaiter().GetResult();
        Assert.True(process.ExitCode == 0, error.Length == 0 ? outputTask.GetAwaiter().GetResult() : error);
    }

    private sealed record ApiState(
        int ProcessId,
        string ProcessStartTime,
        string Address,
        string ControlToken,
        string? ProcessNamespace = null);
}
