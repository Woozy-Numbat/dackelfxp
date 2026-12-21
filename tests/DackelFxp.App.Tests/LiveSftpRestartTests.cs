using System.Text.Json;
using Avalonia.Headless.XUnit;
using DackelFxp.App.Services;
using DackelFxp.App.ViewModels;
using DackelFxp.App.Views;
using DackelFxp.Core.Sites;

namespace DackelFxp.App.Tests;

public sealed class LiveSftpRestartTests
{
    // Run the same test in separate processes with the record, restore, and fallback phases.
    // The fixture supplies a dedicated profile, credentials, and the expected host key.
    [AvaloniaFact]
    public async Task Remembers_Remote_Folder_Across_Process_Restarts()
    {
        var setupPath = Environment.GetEnvironmentVariable("DACKELFXP_LIVE_SFTP_SETUP");
        Assert.SkipWhen(string.IsNullOrEmpty(setupPath), "Set DACKELFXP_LIVE_SFTP_SETUP to run against a live SFTP fixture.");
        var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(setupPath!),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var phase = Environment.GetEnvironmentVariable("DACKELFXP_LIVE_SFTP_PHASE");
        Assert.Contains(phase, new[] { "record", "restore", "fallback" });

        var previousConfig = Environment.GetEnvironmentVariable("DACKELFXP_CONFIG");
        Environment.SetEnvironmentVariable("DACKELFXP_CONFIG", fixture.Profile);
        var services = new AppServices();
        App.Services = services;
        App.ApplyLanguage();
        if (phase == "record")
        {
            Assert.Empty(services.Sites.Sites);
            services.Settings.Current.CheckForUpdates = false;
            services.Settings.Current.RememberLastRemoteFolder = true;
            services.Sites.AddOrUpdate(new Site
            {
                Name = "Live SFTP fixture", Protocol = SiteProtocol.Sftp, Host = fixture.Host, Port = fixture.Port,
                User = fixture.User, Password = fixture.Password, RemotePath = fixture.StartFolder,
                TrustedHostKey = fixture.HostKey,
            });
        }
        Assert.True(services.Settings.Current.RememberLastRemoteFolder);
        var site = Assert.Single(services.Sites.Sites);
        if (phase != "record")
            Assert.Equal(fixture.LastFolder, services.Settings.Current.LastRemoteFolders[site.Id]);

        var vm = new MainWindowViewModel(services);
        var window = new MainWindow { DataContext = vm };
        services.Dialogs.Owner = window;
        window.Show();
        try
        {
            await UiFixture.WaitUntilAsync(() => vm.Right.CurrentPath.Length > 0);
            await vm.Right.ConnectAsync(site).WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(phase == "restore" ? fixture.LastFolder : fixture.StartFolder, vm.Right.CurrentPath);
            Assert.Equal(fixture.StartFolder, site.RemotePath);
            if (phase == "record")
            {
                await vm.Right.NavigateAsync(fixture.LastFolder).WaitAsync(TimeSpan.FromSeconds(20));
                Assert.Equal(fixture.LastFolder, vm.Right.CurrentPath);
            }
        }
        finally
        {
            window.Close();
            services.Shutdown();
            Environment.SetEnvironmentVariable("DACKELFXP_CONFIG", previousConfig);
        }
    }

    private sealed record Fixture(string Profile, string Host, int Port, string User, string Password, string HostKey,
        string StartFolder, string LastFolder);
}
