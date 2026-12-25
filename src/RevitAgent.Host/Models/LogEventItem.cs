namespace RevitAgent.Host.Models
{
    /// <summary>Something the dashboard itself did or noticed (gateway, connections, settings); tool calls are in the audit log.</summary>
    public class LogEventItem
    {
        public string Timestamp { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public string Details { get; set; } = string.Empty;
    }
}
