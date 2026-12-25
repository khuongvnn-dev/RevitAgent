namespace RevitAgent.Host.Services
{
    using System;
    using System.IO;
    using System.Text;
    using System.Text.Json;

    /// <summary>
    /// Adds RevitAgent to <c>~/.cursor/mcp.json</c>, the MCP servers of Cursor (called Grok Build since 2026-11-30): its window and its
    /// terminal program both read that file. Only the entry "revitagent" changes; other servers, comments and the layout stay.
    /// </summary>
    public static class CursorConfig
    {
        private const string ServersKey = "mcpServers";
        private const string ServerName = "revitagent";

        /// <summary>From the environment first, as Cursor itself looks for the home folder.</summary>
        public static string DefaultPath => Path.Combine(
            Environment.GetEnvironmentVariable("USERPROFILE") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cursor", "mcp.json");

        /// <exception cref="JsonException">The file is not what Cursor expects; it is left alone.</exception>
        public static void Connect(string path, string shimPath)
        {
            var updated = WithServer(File.Exists(path) ? File.ReadAllText(path) : string.Empty, shimPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, updated); // in place, so that a link to the file stays a link
        }

        /// <summary>The text of the file with the server added, or replaced when it was there.</summary>
        public static string WithServer(string json, string shimPath)
        {
            var server = $"{{ \"type\": \"stdio\", \"command\": {JsonSerializer.Serialize(shimPath)}, \"args\": [] }}";
            if (string.IsNullOrWhiteSpace(json))
            {
                json = "{}";
            }

            var bytes = Encoding.UTF8.GetBytes(json);
            var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = OpenObject(ref reader);
            int servers = -1, start = -1, end = -1;
            bool anythingElse = false, anyServer = false;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                if (!reader.ValueTextEquals(ServersKey))
                {
                    anythingElse = true;
                    reader.Read();
                    reader.Skip();
                    continue;
                }

                servers = OpenObject(ref reader);
                while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
                {
                    anyServer = true;
                    var isOurs = reader.ValueTextEquals(ServerName);
                    reader.Read();
                    var from = (int)reader.TokenStartIndex;
                    reader.Skip();
                    if (isOurs)
                    {
                        (start, end) = (from, (int)reader.BytesConsumed);
                    }
                }
            }

            while (reader.Read())
            {
                // To the end: text after the object makes the file unreadable for Cursor too.
            }

            return end >= 0 ? Put(start, end, server)
                : servers >= 0 ? Put(servers, servers, $"\n    \"{ServerName}\": {server}{(anyServer ? "," : "\n  ")}")
                : Put(root, root, $"\n  \"{ServersKey}\": {{\n    \"{ServerName}\": {server}\n  }}{(anythingElse ? "," : "\n")}");

            string Put(int from, int to, string text) => Encoding.UTF8.GetString(bytes, 0, from) + text + Encoding.UTF8.GetString(bytes, to, bytes.Length - to);
        }

        /// <summary>Steps into the object that comes next; where its content begins.</summary>
        private static int OpenObject(ref Utf8JsonReader reader) => reader.Read() && reader.TokenType == JsonTokenType.StartObject
            ? (int)reader.BytesConsumed
            : throw new JsonException("An object was expected.");
    }
}
