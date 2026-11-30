using Nancy;
using System;
using System.Collections.Concurrent;
using System.Configuration;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Wexflow.Server
{
    public static class AuthRateLimiter
    {
        private sealed class AttemptWindow
        {
            public int Count { get; set; }
            public DateTime WindowStartUtc { get; set; }
            public DateTime? LockedUntilUtc { get; set; }
        }

        private sealed class PasswordResetTokenEntry
        {
            public string Username { get; set; }
            public DateTime ExpiresAtUtc { get; set; }
        }

        private static int MaxLoginFailuresPerUser => GetConfigInt("MaxLoginFailuresPerUser", 5);
        private static int MaxLoginFailuresPerIp => GetConfigInt("MaxLoginFailuresPerIp", 15);
        private static TimeSpan LoginWindow => TimeSpan.FromMinutes(GetConfigInt("LoginWindowMinutes", 30));
        private static TimeSpan LoginLockoutDuration => TimeSpan.FromMinutes(GetConfigInt("LoginLockoutMinutes", 30));

        private static int MaxResetRequestsPerWindow => GetConfigInt("MaxResetRequestsPerWindow", 3);
        private static int MaxConfirmAttemptsPerWindow => GetConfigInt("MaxConfirmAttemptsPerWindow", 5);
        private static TimeSpan ResetWindow => TimeSpan.FromMinutes(GetConfigInt("ResetWindowMinutes", 30));
        private static TimeSpan ResetTokenLifetime => TimeSpan.FromMinutes(GetConfigInt("ResetTokenLifetimeMinutes", 30));

        private static readonly ConcurrentDictionary<string, AttemptWindow> UserLoginAttempts =
            new ConcurrentDictionary<string, AttemptWindow>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, AttemptWindow> IpLoginAttempts =
            new ConcurrentDictionary<string, AttemptWindow>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, AttemptWindow> ResetRequests =
            new ConcurrentDictionary<string, AttemptWindow>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, AttemptWindow> ConfirmAttempts =
            new ConcurrentDictionary<string, AttemptWindow>(StringComparer.OrdinalIgnoreCase);

        private static readonly ConcurrentDictionary<string, PasswordResetTokenEntry> ResetTokens =
            new ConcurrentDictionary<string, PasswordResetTokenEntry>(StringComparer.Ordinal);

        private static int GetConfigInt(string key, int defaultValue)
        {
            var raw = ConfigurationManager.AppSettings[key];
            return int.TryParse(raw, out var value) && value > 0
                ? value
                : defaultValue;
        }

        public static string GetClientIp(Request request)
        {
            return !string.IsNullOrWhiteSpace(request?.UserHostAddress)
                ? request.UserHostAddress
                : "unknown";
        }

        public static bool IsLoginBlocked(string username, string clientIp, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            var now = DateTime.UtcNow;

            if (!string.IsNullOrWhiteSpace(username) &&
                IsBlocked(UserLoginAttempts, username.Trim(), now, out var userRetry))
            {
                retryAfterSeconds = userRetry;
                return true;
            }

            if (!string.IsNullOrWhiteSpace(clientIp) &&
                IsBlocked(IpLoginAttempts, clientIp, now, out var ipRetry))
            {
                retryAfterSeconds = ipRetry;
                return true;
            }

            return false;
        }

        public static void RecordFailedLogin(string username, string clientIp)
        {
            var now = DateTime.UtcNow;

            if (!string.IsNullOrWhiteSpace(username))
            {
                RecordFailure(UserLoginAttempts, username.Trim(), MaxLoginFailuresPerUser, LoginWindow, LoginLockoutDuration, now);
            }

            if (!string.IsNullOrWhiteSpace(clientIp))
            {
                RecordFailure(IpLoginAttempts, clientIp, MaxLoginFailuresPerIp, LoginWindow, LoginLockoutDuration, now);
            }
        }

        public static void ResetLoginAttempts(string username, string clientIp)
        {
            if (!string.IsNullOrWhiteSpace(username))
            {
                UserLoginAttempts.TryRemove(username.Trim(), out _);
            }

            if (!string.IsNullOrWhiteSpace(clientIp))
            {
                IpLoginAttempts.TryRemove(clientIp, out _);
            }
        }

        public static bool TryConsumeResetQuota(string username, string clientIp, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            var now = DateTime.UtcNow;

            if (!string.IsNullOrWhiteSpace(clientIp) &&
                !TryConsumeQuota(ResetRequests, "ip:" + clientIp, MaxResetRequestsPerWindow, ResetWindow, now, out retryAfterSeconds))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(username) &&
                !TryConsumeQuota(ResetRequests, "user:" + username.Trim(), MaxResetRequestsPerWindow, ResetWindow, now, out retryAfterSeconds))
            {
                return false;
            }

            return true;
        }

        public static bool TryConsumeConfirmQuota(string clientIp, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            var now = DateTime.UtcNow;

            if (!string.IsNullOrWhiteSpace(clientIp) &&
                !TryConsumeQuota(ConfirmAttempts, "ip:" + clientIp, MaxConfirmAttemptsPerWindow, ResetWindow, now, out retryAfterSeconds))
            {
                return false;
            }

            return true;
        }

        public static string IssuePasswordResetToken(string username)
        {
            PurgeExpiredTokens();

            foreach (var kvp in ResetTokens.Where(x => string.Equals(x.Value.Username, username, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                ResetTokens.TryRemove(kvp.Key, out _);
            }

            var tokenBytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(tokenBytes);
            }

            var rawToken = Convert.ToBase64String(tokenBytes)
                .Replace('+', '-')
                .Replace('/', '_')
                .TrimEnd('=');

            var tokenHash = ComputeSha256Hex(rawToken);
            ResetTokens[tokenHash] = new PasswordResetTokenEntry
            {
                Username = username,
                ExpiresAtUtc = DateTime.UtcNow.Add(ResetTokenLifetime)
            };

            return rawToken;
        }

        public static bool TryConsumePasswordResetToken(string rawToken, out string username)
        {
            username = null;
            if (string.IsNullOrWhiteSpace(rawToken))
            {
                return false;
            }

            PurgeExpiredTokens();

            var tokenHash = ComputeSha256Hex(rawToken.Trim());
            if (!ResetTokens.TryRemove(tokenHash, out var entry))
            {
                return false;
            }

            if (DateTime.UtcNow > entry.ExpiresAtUtc)
            {
                return false;
            }

            username = entry.Username;
            return true;
        }

        private static void PurgeExpiredTokens()
        {
            var now = DateTime.UtcNow;
            foreach (var kvp in ResetTokens)
            {
                if (now > kvp.Value.ExpiresAtUtc)
                {
                    ResetTokens.TryRemove(kvp.Key, out _);
                }
            }
        }

        private static string ComputeSha256Hex(string input)
        {
            using (var sha256 = SHA256.Create())
            {
                var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(input));
                return BitConverter.ToString(bytes).Replace("-", string.Empty);
            }
        }

        private static bool IsBlocked(ConcurrentDictionary<string, AttemptWindow> store, string key, DateTime now, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            if (!store.TryGetValue(key, out var entry))
            {
                return false;
            }

            lock (entry)
            {
                if (entry.LockedUntilUtc.HasValue)
                {
                    if (now < entry.LockedUntilUtc.Value)
                    {
                        retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((entry.LockedUntilUtc.Value - now).TotalSeconds));
                        return true;
                    }

                    store.TryRemove(key, out _);
                }
            }

            return false;
        }

        private static void RecordFailure(
            ConcurrentDictionary<string, AttemptWindow> store,
            string key,
            int maxFailures,
            TimeSpan window,
            TimeSpan lockoutDuration,
            DateTime now)
        {
            var entry = store.GetOrAdd(key, _ => new AttemptWindow { WindowStartUtc = now });
            lock (entry)
            {
                if (entry.LockedUntilUtc.HasValue && now >= entry.LockedUntilUtc.Value)
                {
                    entry.Count = 0;
                    entry.WindowStartUtc = now;
                    entry.LockedUntilUtc = null;
                }
                else if (now - entry.WindowStartUtc > window)
                {
                    entry.Count = 0;
                    entry.WindowStartUtc = now;
                }

                entry.Count++;
                if (entry.Count >= maxFailures)
                {
                    entry.LockedUntilUtc = now.Add(lockoutDuration);
                }
            }
        }

        private static bool TryConsumeQuota(
            ConcurrentDictionary<string, AttemptWindow> store,
            string key,
            int maxRequests,
            TimeSpan window,
            DateTime now,
            out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            var entry = store.GetOrAdd(key, _ => new AttemptWindow { WindowStartUtc = now });
            lock (entry)
            {
                if (now - entry.WindowStartUtc > window)
                {
                    entry.Count = 0;
                    entry.WindowStartUtc = now;
                }

                if (entry.Count >= maxRequests)
                {
                    var resetAt = entry.WindowStartUtc.Add(window);
                    retryAfterSeconds = Math.Max(1, (int)Math.Ceiling((resetAt - now).TotalSeconds));
                    return false;
                }

                entry.Count++;
                return true;
            }
        }
    }
}