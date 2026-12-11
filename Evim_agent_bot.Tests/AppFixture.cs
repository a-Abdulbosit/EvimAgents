using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Xunit;

namespace Evim_agent_bot.Tests;

/// <summary>
/// Runs only when EVIM_TEST_DB names a throw-away PostgreSQL database whose name contains "test"
/// (it is wiped before the run), e.g.
/// EVIM_TEST_DB="Host=localhost;Username=postgres;Password=pw;Database=evim_test" dotnet test
/// </summary>
public sealed class DbFactAttribute : FactAttribute
{
    public DbFactAttribute()
    {
        if (string.IsNullOrEmpty(AppFixture.Db)) Skip = "Set EVIM_TEST_DB to a test database to run the API tests";
    }
}

[CollectionDefinition("api")]
public sealed class ApiCollection : ICollectionFixture<AppFixture>;

public sealed class AppFixture : IAsyncLifetime
{
    public static string? Db => Environment.GetEnvironmentVariable("EVIM_TEST_DB");
    public const long Manager = 111, Agent = 222, Agent2 = 333, Stranger = 999;
    public const string Password = "test-password";

    private WebApplicationFactory<Program>? _factory;
    public NpgsqlDataSource Sql { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        if (string.IsNullOrEmpty(Db)) return;
        var csb = new NpgsqlConnectionStringBuilder(Db);
        if (csb.Database is not { } name || !name.Contains("test", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("EVIM_TEST_DB must name a database with \"test\" in its name: it is wiped.");

        Sql = NpgsqlDataSource.Create(Db);
        await using (var cmd = Sql.CreateCommand("DROP SCHEMA public CASCADE; CREATE SCHEMA public;"))
            await cmd.ExecuteNonQueryAsync();

        Environment.SetEnvironmentVariable("EVIM_CLIENTS_DB", Db);
        Environment.SetEnvironmentVariable("TELEGRAM_BOT_TOKEN", TelegramInitDataTests.Token);
        Environment.SetEnvironmentVariable("ADMIN_PASSWORD", Password);
        Environment.SetEnvironmentVariable("MANAGER_TELEGRAM_IDS", Manager.ToString());
        Environment.SetEnvironmentVariable("AGENT_TELEGRAM_IDS", $"{Agent},{Agent2}");
        Environment.SetEnvironmentVariable("REMINDER_HOUR", "-1");
        Environment.SetEnvironmentVariable("REPORT_HOUR", "-1");
        Environment.SetEnvironmentVariable("PUBLIC_URL", null);
        Environment.SetEnvironmentVariable("PREVIEW_ONLY_FOR", null);
        Environment.SetEnvironmentVariable("LEGACY_SYNC", "false");

        _factory = new WebApplicationFactory<Program>();
        _ = _factory.Server; // starts the app: migrations and seeding run now
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null) await _factory.DisposeAsync();
        if (Sql is not null) await Sql.DisposeAsync();
    }

    public IServiceProvider Services => _factory!.Services;

    /// <summary>A client with its own cookies, like one phone. https so the Secure login cookie is kept.</summary>
    public HttpClient Client() =>
        _factory!.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true });

    public async Task<HttpClient> LoginAs(long telegramId, string firstName = "Test")
    {
        var http = Client();
        var res = await http.PostAsJsonAsync("/auth/telegram", new
        {
            initData = TelegramInitDataTests.Sign(TelegramInitDataTests.Token, DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                JsonSerializer.Serialize(new { id = telegramId, first_name = firstName })),
        });
        res.EnsureSuccessStatusCode();
        return http;
    }

    public async Task<int> ExecAsync(string sql, params (string, object)[] args)
    {
        await using var cmd = Sql.CreateCommand(sql);
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        return await cmd.ExecuteNonQueryAsync();
    }

    public async Task<T> ScalarAsync<T>(string sql, params (string, object)[] args)
    {
        await using var cmd = Sql.CreateCommand(sql);
        foreach (var (k, v) in args) cmd.Parameters.AddWithValue(k, v);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }
}
