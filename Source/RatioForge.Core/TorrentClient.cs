namespace RatioForge
{
    public class TorrentClient
    {
        internal TorrentClient(string name)
        {
            this.DefNumWant = 200;
            this.Name = name;
        }

        internal int DefNumWant { get; set; }

        internal bool HashUpperCase { get; set; }

        internal string Headers { get; set; } = string.Empty;

        internal string HttpProtocol { get; set; } = string.Empty;

        internal string Key { get; set; } = string.Empty;

        internal string Name { get; set; }

        internal string PeerID { get; set; } = string.Empty;

        internal string Query { get; set; } = string.Empty;
    }
}
