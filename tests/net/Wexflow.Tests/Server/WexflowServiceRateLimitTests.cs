using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using Wexflow.Server;
using Task = System.Threading.Tasks.Task;

namespace Wexflow.Tests.Server
{
    [TestClass]
    [DoNotParallelize]
    public class WexflowServiceRateLimitTests
    {
        private static WexflowServiceFixture _fx;

        [ClassInitialize]
        public static async Task ClassInitialize(TestContext context)
        {
            var overrides = new Dictionary<string, string>
            {
                ["MaxLoginFailuresPerUser"] = "3",
                ["MaxLoginFailuresPerIp"] = "100",
                ["LoginWindowMinutes"] = "15",
                ["LoginLockoutMinutes"] = "15",
                ["MaxResetRequestsPerWindow"] = "2",
                ["MaxConfirmAttemptsPerWindow"] = "2",
                ["ResetWindowMinutes"] = "15",
                ["ResetTokenLifetimeMinutes"] = "15"
            };

            _fx = new WexflowServiceFixture(overrides);
            await _fx.InitializeAsync();
        }

        [ClassCleanup]
        public static async Task ClassCleanup()
        {
            if (_fx != null)
            {
                await _fx.DisposeAsync();
            }
        }

        [TestMethod]
        public async Task Login_ExceedingFailureLimit_Returns429WithRetryAfter()
        {
            var username = $"lockout_user_{System.Guid.NewGuid():N}".Substring(0, 20);

            for (var i = 0; i < 3; i++)
            {
                using (var failResp = await _fx.Client.PostAsync(
                    $"/{WexflowService.ROOT}/login",
                    WexflowServiceFixture.JsonContent(new { username, password = "wrong-password" })))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, failResp.StatusCode, $"Attempt {i + 1} should return 401.");
                }
            }

            using (var lockedResp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/login",
                WexflowServiceFixture.JsonContent(new { username, password = "wrong-password" })))
            {
                Assert.AreEqual((HttpStatusCode)429, lockedResp.StatusCode);
                Assert.IsTrue(lockedResp.Headers.TryGetValues("Retry-After", out var retryAfterValues));
                Assert.IsTrue(int.TryParse(retryAfterValues.FirstOrDefault(), out var retryAfterSeconds) && retryAfterSeconds > 0);
            }
        }

        [TestMethod]
        public async Task VerifyPassword_AfterUserLockout_Returns429WithRetryAfter()
        {
            var username = $"vp_lock_{System.Guid.NewGuid():N}".Substring(0, 18);
            const string password = "Strong!Password2026";

            WexflowServer.WexflowEngine.InsertUser(
                username,
                password,
                Core.Db.UserProfile.Restricted,
                $"{username}@wexflow.local");

            try
            {
                for (var i = 0; i < 3; i++)
                {
                    using (var req = _fx.CreateRequest(HttpMethod.Post, "verify-password", _fx.AdminToken,
                        WexflowServiceFixture.JsonContent(new { username, password = "wrong-password" })))
                    using (var resp = await _fx.Client.SendAsync(req))
                    {
                        Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                        Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                    }
                }

                using (var lockedReq = _fx.CreateRequest(HttpMethod.Post, "verify-password", _fx.AdminToken,
                    WexflowServiceFixture.JsonContent(new { username, password })))
                using (var lockedResp = await _fx.Client.SendAsync(lockedReq))
                {
                    Assert.AreEqual((HttpStatusCode)429, lockedResp.StatusCode);
                    Assert.IsTrue(lockedResp.Headers.Contains("Retry-After"));
                }
            }
            finally
            {
                WexflowServer.WexflowEngine.DeleteUser(username, password);
            }
        }

        [TestMethod]
        public async Task ResetPassword_ExceedingQuota_Returns429WithRetryAfter()
        {
            var username = $"reset_quota_{System.Guid.NewGuid():N}".Substring(0, 18);

            for (var i = 0; i < 2; i++)
            {
                using (var okResp = await _fx.Client.PostAsync(
                    $"/{WexflowService.ROOT}/reset-password?u={username}", null))
                {
                    Assert.AreEqual(HttpStatusCode.OK, okResp.StatusCode, $"Reset request {i + 1} should return 200.");
                }
            }

            using (var throttledResp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/reset-password?u={username}", null))
            {
                Assert.AreEqual((HttpStatusCode)429, throttledResp.StatusCode);
                Assert.IsTrue(throttledResp.Headers.TryGetValues("Retry-After", out var retryAfterValues));
                Assert.IsTrue(int.TryParse(retryAfterValues.FirstOrDefault(), out var retryAfterSeconds) && retryAfterSeconds > 0);
            }
        }

        [TestMethod]
        public async Task ConfirmPasswordReset_ExceedingQuota_Returns429WithRetryAfter()
        {
            for (var i = 0; i < 2; i++)
            {
                using (var badResp = await _fx.Client.PostAsync(
                    $"/{WexflowService.ROOT}/confirm-password-reset",
                    WexflowServiceFixture.JsonContent(new { token = "invalid-token", newPassword = "NewStrongPassword!2026" })))
                {
                    Assert.AreEqual(HttpStatusCode.BadRequest, badResp.StatusCode, $"Confirm attempt {i + 1} should return 400.");
                }
            }

            using (var throttledResp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/confirm-password-reset",
                WexflowServiceFixture.JsonContent(new { token = "invalid-token", newPassword = "NewStrongPassword!2026" })))
            {
                Assert.AreEqual((HttpStatusCode)429, throttledResp.StatusCode);
                Assert.IsTrue(throttledResp.Headers.TryGetValues("Retry-After", out var retryAfterValues));
                Assert.IsTrue(int.TryParse(retryAfterValues.FirstOrDefault(), out var retryAfterSeconds) && retryAfterSeconds > 0);
            }
        }
    }
}