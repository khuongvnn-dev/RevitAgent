namespace RevitAgent.Host.Services
{
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;
    using RevitAgent.Core;
    using RevitAgent.Core.Mcp;

    /// <summary>
    /// Dashboard-facing wrapper around the gateway's MCP pipe listener (RevitAgent.Core).
    /// AI clients connect through RevitAgent.Shim (stdio relay) to <c>\\.\pipe\revitagent-mcp</c>;
    /// every tool call is executed by the Core <see cref="RevitAgent.Core.Tools.ToolRegistry"/>. Connections and status
    /// lines go to the dashboard log; the log page reads the calls themselves from the audit log.
    /// </summary>
    public sealed class HostIpcService : IHostIpcService
    {
        private readonly GatewayPipeListener _listener;
        private readonly GatewayEvents _events;
        private readonly IAuditLogService _logService;
        private readonly HashSet<int> _bridgePids = new();
        private readonly object _gate = new();

        public HostIpcService(GatewayPipeListener listener, GatewayEvents events, IAuditLogService logService)
        {
            _listener = listener ?? throw new ArgumentNullException(nameof(listener));
            _events = events ?? throw new ArgumentNullException(nameof(events));
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));

            _events.ClientConnected += id => _logService.AddLog("MCP", "Client Connected", $"AI client connected ({id}).");
            _events.ClientDisconnected += id => _logService.AddLog("MCP", "Client Disconnected", $"AI client disconnected ({id}).");
            _events.Status += (category, message) => _logService.AddLog(category, category, message);
            _events.BridgeStateChanged += OnBridgeStateChanged;
        }

        public bool IsRunning => _listener.IsRunning;

        public string ActivePipeName => _listener.PipeName ?? HostInstance.PipeName;

        public bool IsBridgeConnected
        {
            get
            {
                lock (_gate)
                {
                    return _bridgePids.Count > 0;
                }
            }
        }

        public event Action<bool>? BridgeConnectionChanged;

        public event Action<bool>? ServerStateChanged;

        public Task StartServerAsync(string pipeName, CancellationToken ct = default)
        {
            if (_listener.IsRunning)
            {
                return Task.CompletedTask;
            }

            _listener.Start(string.IsNullOrWhiteSpace(pipeName) ? HostInstance.PipeName : pipeName);
            ServerStateChanged?.Invoke(true);
            _logService.AddLog("IPC", "Gateway Started", $"MCP gateway listening on \\\\.\\pipe\\{ActivePipeName}");
            return Task.CompletedTask;
        }

        public async Task StopServerAsync()
        {
            if (!_listener.IsRunning)
            {
                return;
            }

            // Back on the caller's thread: the listeners of this event change lists that belong to the window.
            await _listener.StopAsync().ConfigureAwait(true);
            ServerStateChanged?.Invoke(false);
            _logService.AddLog("IPC", "Gateway Stopped", "MCP gateway stopped.");
        }

        /// <summary>At exit the window is gone, so nobody is told.</summary>
        public async ValueTask DisposeAsync() => await _listener.StopAsync().ConfigureAwait(false);

        private void OnBridgeStateChanged(int pid, bool connected)
        {
            bool before, after;
            lock (_gate)
            {
                before = _bridgePids.Count > 0;
                if (connected)
                {
                    _bridgePids.Add(pid);
                }
                else
                {
                    _bridgePids.Remove(pid);
                }

                after = _bridgePids.Count > 0;
            }

            _logService.AddLog("BRIDGE", connected ? "Bridge Connected" : "Bridge Disconnected", $"Revit pid {pid}");
            if (before != after)
            {
                BridgeConnectionChanged?.Invoke(after);
            }
        }
    }
}
