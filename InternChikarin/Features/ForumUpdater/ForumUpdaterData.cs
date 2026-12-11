using System.Collections.Generic;

namespace TechnicianChikarin.Features.ForumUpdater
{
    internal class ForumUpdaterData
    {
        public List<ulong> WatchedChannelIds { get; set; } = new();

        public double UpdateIntervalHours { get; set; } = 2;

        public Dictionary<ulong, ForumThreadEntry> Threads { get; set; } = new();

        public HashSet<ulong> ExcludedThreadIds { get; set; } = new();
    }

    internal class ForumThreadEntry
    {
        public ulong ChannelId { get; set; }

        public string ReleasePage { get; set; }

        public string LatestVersion { get; set; }
    }
}
