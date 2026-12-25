namespace RevitAgent.Tests
{
    using System;
    using System.Threading.Tasks;
    using Microsoft.Extensions.DependencyInjection;
    using RevitAgent.Host;
    using RevitAgent.Host.Converters;
    using RevitAgent.Host.Services;
    using RevitAgent.Host.ViewModels;
    using Xunit;

    public class ViewModelTests
    {
        [Fact]
        public async Task DependencyInjection_ResolvesAllServicesAndViewModels_Successfully()
        {
            // Arrange: isolated gateway home so nothing touches the user's real %LOCALAPPDATA%\RevitAgent
            var services = new ServiceCollection();
            var home = TestGateway.NewTempDir("revitagent_di_");
            App.ConfigureAppServices(services, new RevitAgent.Core.AgentPaths(home));

            await using var provider = services.BuildServiceProvider();

            // Act & Assert - Services
            Assert.StartsWith(home, provider.GetRequiredService<IEncryptedConfigService>().ConfigFilePath); // was the real home until 2026-12-25
            Assert.NotNull(provider.GetRequiredService<IAuditLogService>());
            Assert.NotNull(provider.GetRequiredService<IHostIpcService>());
            Assert.NotNull(provider.GetRequiredService<IThemeService>());
            Assert.NotNull(provider.GetRequiredService<INotificationService>());
            Assert.NotNull(provider.GetRequiredService<RevitAgent.Core.Revit.RevitProcessService>());
            Assert.NotNull(provider.GetRequiredService<RevitAgent.Core.Tools.ToolRegistry>());
            Assert.NotNull(provider.GetRequiredService<RevitAgent.Core.Notify.INotifier>());
            Assert.NotNull(provider.GetRequiredService<RevitAgent.Core.Notify.IHumanEscalation>());
            Assert.NotNull(provider.GetRequiredService<RevitAgent.Core.Notify.TelegramConfigStore>());

            // Act & Assert - ViewModels
            Assert.NotNull(provider.GetRequiredService<ActivityLogViewModel>());
            Assert.NotNull(provider.GetRequiredService<SettingsViewModel>());
            Assert.NotNull(provider.GetRequiredService<DashboardViewModel>());
            Assert.NotNull(provider.GetRequiredService<NowViewModel>());
            Assert.NotNull(provider.GetRequiredService<RunHistoryViewModel>());
            Assert.NotNull(provider.GetRequiredService<ScenarioRunnerViewModel>());
            Assert.NotNull(provider.GetRequiredService<AddinAllowlistViewModel>());
            Assert.NotNull(provider.GetRequiredService<MainViewModel>());
        }

        [Fact]
        public void SettingsViewModel_SaveConfig_PersistsPipeNameAndReportsSuccess()
        {
            using var rig = new Host.HostRig();
            var vm = rig.NewSettings();

            vm.IpcPipeName = "test-pipe-custom";
            vm.SaveConfigCommand.Execute(null);

            Assert.True(vm.IsConfigStatusSuccess);
            Assert.Equal("test-pipe-custom", rig.Config.LoadConfig().IpcPipeName);
        }

        [Fact]
        public async Task DashboardViewModel_ToggleServer_OpensAndClosesTheGateway()
        {
            using var rig = new Host.HostRig();
            var vm = rig.Dashboard;

            Assert.False(vm.IsServerRunning);
            await vm.ToggleServerCommand.ExecuteAsync(null);
            Assert.True(vm.IsServerRunning);
            await vm.ToggleServerCommand.ExecuteAsync(null);
            Assert.False(vm.IsServerRunning);
        }

        [Fact]
        public void ValueConverters_EvaluateCorrectly()
        {
            // BoolToVisibilityConverter
            var boolVisConv = new BoolToVisibilityConverter();
            Assert.Equal(System.Windows.Visibility.Visible, boolVisConv.Convert(true, typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(System.Windows.Visibility.Collapsed, boolVisConv.Convert(false, typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));

            var invertedBoolVisConv = new BoolToVisibilityConverter { Inverted = true };
            Assert.Equal(System.Windows.Visibility.Collapsed, invertedBoolVisConv.Convert(true, typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(System.Windows.Visibility.Visible, invertedBoolVisConv.Convert(false, typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));

            // NullToVisibilityConverter
            var nullVisConv = new NullToVisibilityConverter();
            Assert.Equal(System.Windows.Visibility.Collapsed, nullVisConv.Convert(null, typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(System.Windows.Visibility.Collapsed, nullVisConv.Convert("", typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(System.Windows.Visibility.Visible, nullVisConv.Convert("Some text", typeof(System.Windows.Visibility), null, System.Globalization.CultureInfo.InvariantCulture));

            // MatchConverter: a group of radio buttons shares one property
            var match = new MatchConverter();
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            Assert.Equal(true, match.Convert(AppPage.Log, typeof(bool), AppPage.Log, culture));
            Assert.Equal(false, match.Convert(AppPage.Now, typeof(bool), AppPage.Log, culture));
            Assert.Equal(System.Windows.Visibility.Visible, match.Convert(AppPage.Log, typeof(System.Windows.Visibility), AppPage.Log, culture));
            Assert.Equal(AppPage.Log, match.ConvertBack(true, typeof(AppPage), AppPage.Log, culture));
            Assert.Equal(System.Windows.Data.Binding.DoNothing, match.ConvertBack(false, typeof(AppPage), AppPage.Log, culture));
        }
    }
}
