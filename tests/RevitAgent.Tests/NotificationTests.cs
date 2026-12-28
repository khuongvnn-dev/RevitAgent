namespace RevitAgent.Tests
{
    using System;
    using System.Linq;
    using System.Threading.Tasks;
    using RevitAgent.Host.Models;
    using RevitAgent.Host.Services;
    using Xunit;

    public class NotificationTests
    {
        [Fact]
        public void NotificationService_ShowMethods_AddItemsWithCorrectProperties()
        {
            // Arrange
            using var service = new NotificationService(defaultDurationSeconds: 4);

            // Act
            var success = service.ShowSuccess("Success Title", "Success details");
            var info = service.ShowInfo("Info Title", "Info details");
            var warn = service.ShowWarning("Warn Title", "Warn details");
            var error = service.ShowError("Error Title", "Error details");

            // Assert
            Assert.Equal(4, service.ActiveToasts.Count);
            Assert.Equal(4, service.History.Count);
            Assert.Equal(4, service.UnreadCount);

            Assert.Equal(NotificationType.Success, success.Type);
            Assert.Equal("Success Title", success.Title);

            Assert.Equal(NotificationType.Info, info.Type);

            Assert.Equal(NotificationType.Warning, warn.Type);

            Assert.Equal(NotificationType.Error, error.Type);
        }

        [Fact]
        public void NotificationService_ActiveToasts_CappedAtMaximumStack()
        {
            // Arrange
            using var service = new NotificationService(defaultDurationSeconds: 10);

            // Act - Push 6 notifications (max active toasts is 4)
            for (int i = 1; i <= 6; i++)
            {
                service.ShowInfo($"Title {i}", $"Message {i}");
            }

            // Assert: Active toasts must be capped at 4, but History retains all 6
            Assert.Equal(4, service.ActiveToasts.Count);
            Assert.Equal(6, service.History.Count);

            // The oldest active toast should be Title 3 (Titles 1 and 2 evicted from active)
            Assert.Equal("Title 3", service.ActiveToasts[0].Title);
            Assert.Equal("Title 6", service.ActiveToasts[3].Title);
        }

        [Fact]
        public void NotificationService_DismissToast_RemovesFromActiveOnly()
        {
            // Arrange
            using var service = new NotificationService();
            var item = service.ShowSuccess("Job Finished", "Export completed");

            Assert.Single(service.ActiveToasts);
            Assert.Single(service.History);

            // Act
            service.DismissToast(item.Id);

            // Assert: Active is empty, but History still preserves it
            Assert.Empty(service.ActiveToasts);
            Assert.Single(service.History);
        }

        [Fact]
        public async Task NotificationService_AutoDismiss_RemovesToastAfterDuration()
        {
            // Arrange
            using var service = new NotificationService();
            var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            service.ToastDismissed += _ => dismissed.TrySetResult();

            // Act: Show with 1 second duration
            service.ShowInfo("Auto Disappearing", "Will close soon", durationSeconds: 1);
            Assert.Single(service.ActiveToasts);
            await dismissed.Task.WaitAsync(TimeSpan.FromSeconds(30)); // a busy machine is late

            // Assert: Toast auto-dismissed from active stack, but remains in history
            Assert.Empty(service.ActiveToasts);
            Assert.Single(service.History);
        }

        [Fact]
        public void NotificationService_MarkAllAsReadAndClearHistory_WorkProperly()
        {
            // Arrange
            using var service = new NotificationService();
            service.ShowInfo("1", "M1");
            service.ShowWarning("2", "M2");

            Assert.Equal(2, service.UnreadCount);

            // Act - Mark all as read
            service.MarkAllAsRead();
            Assert.Equal(0, service.UnreadCount);
            Assert.True(service.History.All(n => n.IsRead));

            // Act - Clear history
            service.ClearHistory();
            Assert.Empty(service.ActiveToasts);
            Assert.Empty(service.History);
            Assert.Equal(0, service.UnreadCount);
        }

        [Fact]
        public void NotificationService_ConcurrentAccess_IsThreadSafe()
        {
            // Arrange
            using var service = new NotificationService(defaultDurationSeconds: 5);
            const int threadCount = 20;

            // Act: Concurrent tasks pushing notifications simultaneously
            Parallel.For(0, threadCount, i =>
            {
                service.Show(
                    i % 2 == 0 ? NotificationType.Info : NotificationType.Success,
                    $"Concurrent {i}",
                    $"Details {i}");
            });

            // Assert: All 20 items in history, ActiveToasts capped safely
            Assert.Equal(threadCount, service.History.Count);
            Assert.True(service.ActiveToasts.Count <= 4);
        }

        [Fact]
        public void SettingsViewModel_Save_KeepsTheNotificationDurationOfTheFile_AndSaysSo()
        {
            using var rig = new Host.HostRig();
            var stored = rig.Config.LoadConfig();
            stored.NotificationDurationSeconds = 7; // no field in the dashboard any more
            rig.Config.SaveConfig(stored);

            rig.NewSettings().SaveConfigCommand.Execute(null);

            Assert.Equal(7, rig.Config.LoadConfig().NotificationDurationSeconds);
            Assert.Equal(NotificationType.Success, Assert.Single(rig.Notifications.ActiveToasts).Type);
        }
    }
}
