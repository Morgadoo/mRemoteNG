namespace mRemoteNG.Core.Config.Import
{
    /// <summary>Tells the kind of a connection file from its extension and first lines, so files can be picked without naming their type.</summary>
    public static class ImportSourceDetector
    {
        private const int HeadLength = 16 * 1024;

        /// <summary>The kind of <paramref name="path"/>, or null when it cannot be told (or the file cannot be read).</summary>
        public static ImportSourceType? Detect(string path)
        {
            string head;
            try
            {
                using var reader = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
                var buffer = new char[HeadLength];
                head = new string(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }

            // Several programs use .xml and .csv, so the content decides and the extension only helps out.
            if (head.TrimStart().StartsWith('<'))
            {
                if (Has("<VanDyke")) return ImportSourceType.SecureCrt;
                if (Has("<RDCMan")) return ImportSourceType.RemoteDesktopConnectionManager;
                if (Has("<configuration") && Has("type=\"database\"")) return ImportSourceType.PuttyConnectionManager;
                if (Has("<mrng:Connections") || Has("<Connections")) return ImportSourceType.MRemoteNGXml;
            }

            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".rdp":
                    return ImportSourceType.RemoteDesktopConnectionFile;
                case ".rdg":
                    return ImportSourceType.RemoteDesktopConnectionManager;
                case ".csv":
                    return head.StartsWith("Name;Id;Parent;", StringComparison.OrdinalIgnoreCase)
                        ? ImportSourceType.MRemoteNGCsv
                        : ImportSourceType.RemoteDesktopManager;
            }

            var isConfig = Path.GetFileName(path) is "config" or "ssh_config"
                || path.EndsWith(".conf", StringComparison.OrdinalIgnoreCase);
            return isConfig && head.Split('\n').Any(line => line.TrimStart().StartsWith("Host ", StringComparison.OrdinalIgnoreCase))
                ? ImportSourceType.OpenSshConfig
                : null;

            bool Has(string text) => head.Contains(text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
