namespace RevitAgent.Host.Services
{
    using System;
    using System.Collections.ObjectModel;
    using System.Linq;
    using System.Text.Json;
    using System.Windows;
    using System.Windows.Threading;
    using RevitAgent.Core.Audit;
    using RevitAgent.Host.Models;

    public sealed class AuditLogService : IAuditLogService
    {
        private const int MaxLogCapacity = 500;
        private readonly object _lock = new();
        private readonly AuditLog? _file;

        /// <param name="file">The events also go to the gateway log, which outlives the window.</param>
        public AuditLogService(AuditLog? file = null) => _file = file;

        public ObservableCollection<LogEventItem> EventLogs { get; } = new();

        public event Action<LogEventItem>? LogAdded;

        public void AddLog(string category, string action, string details)
        {
            _file?.Diagnostic($"[{category}] {action}: {details}");
            var item = new LogEventItem
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss.fff"),
                Category = category,
                Action = action,
                Details = details,
            };

            void DispatchAdd()
            {
                lock (_lock)
                {
                    EventLogs.Insert(0, item);
                    if (EventLogs.Count > MaxLogCapacity)
                    {
                        EventLogs.RemoveAt(EventLogs.Count - 1);
                    }
                }
                LogAdded?.Invoke(item);
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                // Never block a background thread on the UI thread (it deadlocked shutdown, 2026-11-20).
                if (!dispatcher.HasShutdownStarted)
                {
                    dispatcher.BeginInvoke(DispatchAdd);
                }
            }
            else
            {
                DispatchAdd();
            }
        }

        public void ClearLogs()
        {
            void DispatchClear()
            {
                lock (_lock)
                {
                    EventLogs.Clear();
                }
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                // Never block a background thread on the UI thread (it deadlocked shutdown, 2026-11-20).
                if (!dispatcher.HasShutdownStarted)
                {
                    dispatcher.BeginInvoke(DispatchClear);
                }
            }
            else
            {
                DispatchClear();
            }
        }

        public string ExportLogsAsJson()
        {
            lock (_lock)
            {
                var exportData = EventLogs.Select(l => new
                {
                    l.Timestamp,
                    l.Category,
                    l.Action,
                    l.Details
                });

                return JsonSerializer.Serialize(exportData, new JsonSerializerOptions { WriteIndented = true });
            }
        }
    }
}
