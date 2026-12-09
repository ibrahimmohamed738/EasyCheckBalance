//  ---------------------------------------------------------------------------------
//  Copyright © eDahab. All rights reserved.
//  ---------------------------------------------------------------------------------
using System.Collections.Concurrent;
namespace easyCheckBalance.Core
{
    public class Repository
    {
        private static readonly ConcurrentDictionary<string, Session> Sessions = new();

        // Holds connection strings and other settings.
        private readonly IConfiguration _config;

        public Repository(IConfiguration config)
        {
            _config= config;
        }

        public void SaveSession(string msisdn, Session session)
        {
            Sessions.AddOrUpdate(msisdn, session, (oldKey, oldValue) => session);
        }

        public Session GetSession(string msisdn)
        {
            Sessions.TryRemove(msisdn, out var session);
            return session;
        }

        /// <summary>Removes and returns sessions whose last prompt got no reply within <paramref name="timeout"/>.</summary>
        public List<(string Msisdn, Session Session)> RemoveExpired(TimeSpan timeout)
        {
            var cutoff = DateTime.UtcNow - timeout;
            var removed = new List<(string, Session)>();
            foreach (var kv in Sessions)
            {
                // TryRemove(KeyValuePair) only removes it if a newer session hasn't replaced it meanwhile.
                if (kv.Value.PromptSentUtc < cutoff && Sessions.TryRemove(kv))
                {
                    removed.Add((kv.Key, kv.Value));
                }
            }

            return removed;
        }
    }
}