using System;
using System.Collections.Generic;

namespace FocusGuard
{
    // The SOCKS proxy sees the destination but cannot read an HTTPS referrer.
    // Keep associations to dedicated asset hosts and admitted first-party sessions.
    internal static class PageResources
    {
        static readonly Dictionary<string, string> owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "substackcdn.com", "substack.com" },
            { "www.substackcdn.com", "substack.com" },
            { "substack-post-media.s3.amazonaws.com", "substack.com" },
            { "i5.walmartimages.com", "walmart.com" },
            { "cdn.kastatic.org", "khanacademy.org" },
            { "fastly.kastatic.org", "khanacademy.org" },
            { "ka-perseus-graphie.s3.amazonaws.com", "khanacademy.org" }
        };

        public static string Owner(string host)
        {
            string owner;
            return owners.TryGetValue(host, out owner) ? owner : null;
        }

        public static bool Matches(string host, string owner)
        {
            return String.Equals(host, owner, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith("." + owner, StringComparison.OrdinalIgnoreCase);
        }

        public static string Site(string host)
        {
            foreach (string domain in sites)
                if (Matches(host, domain)) return domain;
            return null;
        }

        static readonly HashSet<string> sites = new HashSet<string>(owners.Values);
    }
}
