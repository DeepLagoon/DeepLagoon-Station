using System.Diagnostics;
using Content.Server.Database;
using NUnit.Framework;

namespace DeepLagoon.AccountService.Tests;

public sealed partial class AccountServiceTests
{
    [Test]
    public async Task ActualBotWhitelistHistoryContractKeepsCompletedBansNonblocking()
    {
        var bot = Environment.GetEnvironmentVariable("ACCOUNT_TEST_BOT_PATH");
        if (bot == null || !File.Exists(Path.Combine(bot, "ss14_api.py")))
            Assert.Ignore("Set ACCOUNT_TEST_BOT_PATH to the companion Bot checkout for the cross-repository test.");
        await using var db = _settings.OpenDatabase();
        var start = DateTime.UtcNow.AddDays(-19);
        db.Ban.Add(new ServerBan { PlayerUserId = _user, Reason = "Synthetic expired", BanTime = start,
            ExpirationTime = start.AddDays(7) });
        var repealed = new ServerBan { PlayerUserId = _other, Reason = "Synthetic repealed", BanTime = start };
        db.Ban.Add(repealed);
        db.Unban.Add(new ServerUnban { Ban = repealed, UnbanTime = start.AddDays(1) });
        await db.SaveChangesAsync();
        Links("INSERT INTO discord_link_history VALUES($id,$uid)", ("$id", Target), ("$uid", _other.ToString()));
        var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("ACCOUNT_TEST_PYTHON") ?? "python")
        {
            WorkingDirectory = bot!, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(Path.Combine(TestContext.CurrentContext.TestDirectory, "whitelist_contract_probe.py"));
        startInfo.ArgumentList.Add(_http.BaseAddress!.ToString().TrimEnd('/'));
        startInfo.Environment["PYTHONPATH"] = bot!;
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
        catch { process.Kill(entireProcessTree: true); throw; }
        Assert.That(process.ExitCode, Is.Zero, await error + await output);
        TestContext.Out.WriteLine(await output);
    }

    [Test]
    public async Task ActualBotAdaptersAndDurableQueueAgreeWithAccountService()
    {
        var bot = Environment.GetEnvironmentVariable("ACCOUNT_TEST_BOT_PATH");
        if (bot == null || !File.Exists(Path.Combine(bot, "economy_api.py")))
            Assert.Ignore("Set ACCOUNT_TEST_BOT_PATH to the companion Bot checkout for the cross-repository test.");
        LinkReviewer();
        await Fund(1000);
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("ACCOUNT_TEST_PYTHON") ?? "python")
        {
            WorkingDirectory = bot!, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        start.ArgumentList.Add(Path.Combine(TestContext.CurrentContext.TestDirectory, "bot_contract_probe.py"));
        start.ArgumentList.Add(_http.BaseAddress!.ToString().TrimEnd('/'));
        start.ArgumentList.Add(_directory);
        start.Environment["PYTHONPATH"] = bot!;
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(90)); }
        catch { process.Kill(entireProcessTree: true); throw; }
        Assert.That(process.ExitCode, Is.Zero, await error + await output);
        Assert.That((await Economy(_user)).Balance, Is.EqualTo(850));
        TestContext.Out.WriteLine(await output);
    }
}
