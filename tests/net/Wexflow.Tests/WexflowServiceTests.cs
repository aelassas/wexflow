using Microsoft.Owin.Hosting;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Owin;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Wexflow.Core;
using Wexflow.Core.Db;
using Wexflow.Server.Contracts;
using Task = System.Threading.Tasks.Task;

namespace Wexflow.Server.Tests
{
    public sealed class TestAppConfiguration : IAppConfiguration
    {
        public Logging Logging { get; set; } = new Logging();
        public Smtp Smtp { get; set; } = new Smtp();
    }

    public sealed class TestStartup
    {
        public void Configuration(IAppBuilder app)
        {
            app.UseNancy(options =>
            {
                options.Bootstrapper = new Bootstrapper(new TestAppConfiguration());
            });
        }
    }

    public sealed class WexflowServiceFixture
    {
        public string TempRoot { get; }
        public string WorkflowsFolder { get; }
        public string RecordsFolder { get; }
        public string RecordsHotFolder { get; }
        public string RecordsTempFolder { get; }
        public string TempFolder { get; }
        public string TasksFolder { get; }
        public string ApprovalFolder { get; }
        public string AdminFolder { get; }
        public string SwaggerFolder { get; }
        public string DatabasePath { get; }
        public string SettingsFile { get; }
        public string TasksNamesFile { get; }
        public string TasksSettingsFile { get; }
        public string GlobalVariablesFile { get; }
        public string XsdPath { get; }

        public string SuperAdminUsername => "admin";
        public string SuperAdminPassword => "WexflowTest!2026#Admin";

        public string BaseUrl { get; private set; }
        private IDisposable _webApp;
        public HttpClient Client { get; private set; }
        public string AdminToken { get; private set; }

        private readonly IDictionary<string, string> _configOverrides;

        public WexflowServiceFixture(IDictionary<string, string> configOverrides = null)
        {
            _configOverrides = configOverrides;
            TempRoot = Path.Combine(Path.GetTempPath(), "WexflowServiceTests_" + Guid.NewGuid().ToString("N"));
            WorkflowsFolder = Path.Combine(TempRoot, "Workflows");
            RecordsFolder = Path.Combine(TempRoot, "Records");
            RecordsHotFolder = Path.Combine(RecordsFolder, "_HotFolder");
            RecordsTempFolder = Path.Combine(RecordsFolder, "_Temp");
            TempFolder = Path.Combine(TempRoot, "Temp");
            TasksFolder = Path.Combine(TempRoot, "Tasks");
            ApprovalFolder = Path.Combine(TempRoot, "Approval");
            AdminFolder = Path.Combine(TempRoot, "Admin");
            SwaggerFolder = Path.Combine(TempRoot, "swagger-ui");
            DatabasePath = Path.Combine(TempRoot, "Wexflow.sqlite");
            SettingsFile = Path.Combine(TempRoot, "Wexflow.xml");
            TasksNamesFile = Path.Combine(TempRoot, "TasksNames.json");
            TasksSettingsFile = Path.Combine(TempRoot, "TasksSettings.json");
            GlobalVariablesFile = Path.Combine(TempRoot, "GlobalVariables.xml");
            XsdPath = Path.Combine(TempRoot, "Workflow.xsd");

            foreach (var dir in new[]
            {
                TempRoot, WorkflowsFolder, RecordsFolder, RecordsHotFolder,
                RecordsTempFolder, TempFolder, TasksFolder, ApprovalFolder,
                AdminFolder, SwaggerFolder
            })
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(Path.Combine(AdminFolder, "index.html"), "<html><body>Admin</body></html>", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(AdminFolder, "forgot-password.html"), "<html><body>Forgot Password</body></html>", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(SwaggerFolder, "index.html"), "<html><body>Swagger</body></html>", new UTF8Encoding(false));

            File.WriteAllText(TasksNamesFile, "[{\"name\":\"Wait\"},{\"name\":\"Now\"},{\"name\":\"FileExists\"}]", new UTF8Encoding(false));
            File.WriteAllText(TasksSettingsFile, "{\"Wait\":[{\"name\":\"duration\"}],\"Now\":[{\"name\":\"culture\"},{\"name\":\"format\"}],\"FileExists\":[{\"name\":\"file\"}]}", new UTF8Encoding(false));
            File.WriteAllText(GlobalVariablesFile, "<?xml version=\"1.0\" encoding=\"utf-8\"?><GlobalVariables></GlobalVariables>", new UTF8Encoding(false));

            var sourceXsd = FindFileUpward("Workflow.xsd");
            if (sourceXsd != null)
            {
                File.Copy(sourceXsd, XsdPath, overwrite: true);
            }
            else
            {
                File.WriteAllText(XsdPath,
                    "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                    "<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" targetNamespace=\"urn:wexflow-schema\" xmlns=\"urn:wexflow-schema\" elementFormDefault=\"qualified\">" +
                    "<xs:element name=\"Workflow\"><xs:complexType><xs:sequence><xs:any minOccurs=\"0\" maxOccurs=\"unbounded\" processContents=\"skip\"/></xs:sequence><xs:anyAttribute processContents=\"skip\"/></xs:complexType></xs:element>" +
                    "</xs:schema>",
                    new UTF8Encoding(false));
            }

            var wexflowXml =
                "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
                "<Wexflow>\n" +
                $"  <Setting name=\"workflowsFolder\" value=\"{EscapeXml(WorkflowsFolder)}\" />\n" +
                $"  <Setting name=\"recordsFolder\" value=\"{EscapeXml(RecordsFolder)}\" />\n" +
                $"  <Setting name=\"recordsHotFolder\" value=\"{EscapeXml(RecordsHotFolder)}\" />\n" +
                $"  <Setting name=\"recordsTempFolder\" value=\"{EscapeXml(RecordsTempFolder)}\" />\n" +
                $"  <Setting name=\"tempFolder\" value=\"{EscapeXml(TempFolder)}\" />\n" +
                $"  <Setting name=\"tasksFolder\" value=\"{EscapeXml(TasksFolder)}\" />\n" +
                $"  <Setting name=\"approvalFolder\" value=\"{EscapeXml(ApprovalFolder)}\" />\n" +
                $"  <Setting name=\"xsd\" value=\"{EscapeXml(XsdPath)}\" />\n" +
                $"  <Setting name=\"tasksNamesFile\" value=\"{EscapeXml(TasksNamesFile)}\" />\n" +
                $"  <Setting name=\"tasksSettingsFile\" value=\"{EscapeXml(TasksSettingsFile)}\" />\n" +
                $"  <Setting name=\"globalVariablesFile\" value=\"{EscapeXml(GlobalVariablesFile)}\" />\n" +
                "  <Setting name=\"dbType\" value=\"SQLite\" />\n" +
                $"  <Setting name=\"connectionString\" value=\"Data Source={EscapeXml(DatabasePath)};Version=3;\" />\n" +
                "</Wexflow>";
            File.WriteAllText(SettingsFile, wexflowXml, new UTF8Encoding(false));
        }

        public async Task InitializeAsync()
        {
            var settings = new Dictionary<string, string>
            {
                ["WexflowSettingsFile"] = SettingsFile,
                ["LogLevel"] = "None",
                ["WexflowServicePort"] = "0",
                ["SuperAdminUsername"] = SuperAdminUsername,
                ["EnableWorkflowsHotFolder"] = "false",
                ["EnableRecordsHotFolder"] = "false",
                ["EnableEmailNotifications"] = "false",
                ["DateTimeFormat"] = "dd-MM-yyyy HH:mm:ss",
                ["Smtp.Host"] = "localhost",
                ["Smtp.Port"] = "25",
                ["Smtp.EnableSsl"] = "false",
                ["Smtp.User"] = "",
                ["Smtp.Password"] = "",
                ["Smtp.From"] = "noreply@wexflow.local",
                ["AdminFolder"] = AdminFolder,
                ["HTTPS"] = "false",
                ["JwtSecret"] = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                ["JwtExpireAtMinutes"] = "120",
                ["MaxLoginFailuresPerUser"] = "50",
                ["MaxLoginFailuresPerIp"] = "100",
                ["LoginWindowMinutes"] = "30",
                ["LoginLockoutMinutes"] = "30",
                ["MaxResetRequestsPerWindow"] = "50",
                ["MaxConfirmAttemptsPerWindow"] = "50",
                ["ResetWindowMinutes"] = "30",
                ["ResetTokenLifetimeMinutes"] = "30",
                ["SwaggerFolder"] = SwaggerFolder
            };

            if (_configOverrides != null)
            {
                foreach (var kvp in _configOverrides)
                {
                    settings[kvp.Key] = kvp.Value;
                }
            }

            foreach (var kv in settings)
            {
                ConfigurationManager.AppSettings[kv.Key] = kv.Value;
                Bootstrapper.Config[kv.Key] = kv.Value;
            }

            WexflowServer.WexflowEngine = new WexflowEngine(
                SettingsFile,
                Core.LogLevel.None,
                enableWorkflowsHotFolder: false,
                SuperAdminUsername,
                enableEmailNotifications: false,
                "localhost",
                25,
                false,
                string.Empty,
                string.Empty,
                "noreply@wexflow.local");

            await WexflowServer.WexflowEngine.Run();
            EnsureSuperAdminExists();

            var port = GetFreeTcpPort();
            BaseUrl = $"http://127.0.0.1:{port}/";
            _webApp = WebApp.Start<TestStartup>(BaseUrl);

            Client = new HttpClient(new HttpClientHandler { UseCookies = false })
            {
                BaseAddress = new Uri(BaseUrl)
            };

            AdminToken = await LoginAsync(SuperAdminUsername, SuperAdminPassword);
        }

        public async Task DisposeAsync()
        {
            if (Client != null)
            {
                Client.Dispose();
                Client = null;
            }

            if (_webApp != null)
            {
                _webApp.Dispose();
                _webApp = null;
            }

            if (WexflowServer.WexflowEngine != null)
            {
                await WexflowServer.WexflowEngine.Stop(false, true);
            }

            try
            {
                if (Directory.Exists(TempRoot))
                {
                    Directory.Delete(TempRoot, recursive: true);
                }
            }
            catch
            {
                // Ignore temp cleanup locks on Windows SQLite handles
            }
        }

        private void EnsureSuperAdminExists()
        {
            var existing = WexflowServer.WexflowEngine.GetUser(SuperAdminUsername);
            if (existing == null)
            {
                WexflowServer.WexflowEngine.InsertUser(
                    SuperAdminUsername,
                    SuperAdminPassword,
                    Core.Db.UserProfile.SuperAdministrator,
                    "admin@wexflow.local");
            }
            else
            {
                WexflowServer.WexflowEngine.UpdatePassword(
                    SuperAdminUsername,
                    Db.HashPassword(SuperAdminPassword));
            }
        }

        public async Task<string> LoginAsync(string username, string password, bool stayConnected = false)
        {
            var payload = JsonConvert.SerializeObject(new
            {
                username,
                password,
                stayConnected
            });
            using (var content = new StringContent(payload, Encoding.UTF8, "application/json"))
            using (var response = await Client.PostAsync($"/{WexflowService.ROOT}/login", content))
            {
                response.EnsureSuccessStatusCode();

                var body = await response.Content.ReadAsStringAsync();
                var obj = JObject.Parse(body);
                return obj.Value<string>("access_token");
            }
        }

        public HttpRequestMessage CreateRequest(HttpMethod method, string relativeUrl, string token = null, HttpContent content = null)
        {
            var req = new HttpRequestMessage(method, $"/{WexflowService.ROOT}/{relativeUrl.TrimStart('/')}");
            if (!string.IsNullOrEmpty(token))
            {
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
            if (content != null)
            {
                req.Content = content;
            }
            return req;
        }

        public static StringContent JsonContent(object obj) =>
            new StringContent(JsonConvert.SerializeObject(obj), Encoding.UTF8, "application/json");

        public static StringContent RawJsonContent(string json) =>
            new StringContent(json, Encoding.UTF8, "application/json");

        private static string EscapeXml(string value) =>
            value.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

        private static int GetFreeTcpPort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static string FindFileUpward(string fileName)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
                dir = dir.Parent;
            }
            return null;
        }
    }

    [TestClass]
    public class WexflowServiceTests
    {
        private static WexflowServiceFixture _fx;
        private static string _sampleXml;
        private static string _sampleJson;

        [ClassInitialize]
        public static async Task ClassInitialize(TestContext context)
        {
            _fx = new WexflowServiceFixture();
            await _fx.InitializeAsync();
            _sampleXml = LoadSampleFile("Workflow_ExecutionGraph.xml");
            _sampleJson = LoadSampleFile("Workflow_ExecutionGraph.json");
        }

        [ClassCleanup]
        public static async Task ClassCleanup()
        {
            if (_fx != null)
            {
                await _fx.DisposeAsync();
            }
        }

        private static string LoadSampleFile(string fileName)
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "Samples", fileName),
                Path.Combine(AppContext.BaseDirectory, fileName)
            };

            foreach (var path in candidates)
            {
                if (File.Exists(path))
                {
                    return File.ReadAllText(path, Encoding.UTF8);
                }
            }

            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var sampleCandidate = Path.Combine(dir.FullName, "Samples", fileName);
                if (File.Exists(sampleCandidate))
                {
                    return File.ReadAllText(sampleCandidate, Encoding.UTF8);
                }

                var candidate = Path.Combine(dir.FullName, fileName);
                if (File.Exists(candidate))
                {
                    return File.ReadAllText(candidate, Encoding.UTF8);
                }
                dir = dir.Parent;
            }

            throw new FileNotFoundException($"Sample workflow file not found: {fileName}");
        }

        // ============================================================
        // Middleware, Greeting & Static Files
        // ============================================================

        [TestMethod]
        public async Task Hello_ReturnsRunningMessage_WithoutAuth()
        {
            using (var resp = await _fx.Client.GetAsync($"/{WexflowService.ROOT}/hello"))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);

                var body = await resp.Content.ReadAsStringAsync();
                StringAssert.Contains(body, "Wexflow Service is running");
            }
        }

        [TestMethod]
        public async Task StaticFile_ForgotPassword_IsAccessibleWithoutAuth()
        {
            using (var resp = await _fx.Client.GetAsync("/forgot-password.html?token=sample"))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);

                var html = await resp.Content.ReadAsStringAsync();
                StringAssert.Contains(html, "Forgot Password");
            }
        }

        [TestMethod]
        public async Task StaticFile_AdminIndexAndSwaggerUi_AreAccessibleWithoutAuth()
        {
            using (var adminResp = await _fx.Client.GetAsync("/index.html"))
            {
                Assert.AreEqual(HttpStatusCode.OK, adminResp.StatusCode);
                var html = await adminResp.Content.ReadAsStringAsync();
                StringAssert.Contains(html, "Admin");
            }

            using (var swaggerResp = await _fx.Client.GetAsync("/swagger-ui/index.html"))
            {
                Assert.AreEqual(HttpStatusCode.OK, swaggerResp.StatusCode);
                var html = await swaggerResp.Content.ReadAsStringAsync();
                Assert.IsFalse(string.IsNullOrWhiteSpace(html));
                StringAssert.Contains(html, "Swagger");
            }
        }

        [TestMethod]
        public async Task TraceMethod_Returns405MethodNotAllowed()
        {
            using (var req = new HttpRequestMessage(HttpMethod.Trace, $"/{WexflowService.ROOT}/hello"))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.MethodNotAllowed, resp.StatusCode);
            }
        }

        [TestMethod]
        public async Task ProtectedEndpoint_WithoutToken_Returns401()
        {
            using (var resp = await _fx.Client.GetAsync($"/{WexflowService.ROOT}/status-count"))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
            }
        }

        // ============================================================
        // Authentication & Password Verification
        // ============================================================

        [TestMethod]
        public async Task Login_InvalidCredentials_Returns401()
        {
            using (var resp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/login",
                WexflowServiceFixture.JsonContent(new { username = _fx.SuperAdminUsername, password = "wrong-password" })))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
            }
        }

        [TestMethod]
        public async Task Login_ValidCredentials_ReturnsTokenAndAuthCookie()
        {
            using (var resp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/login",
                WexflowServiceFixture.JsonContent(new { username = _fx.SuperAdminUsername, password = _fx.SuperAdminPassword, stayConnected = false })))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);

                var obj = JObject.Parse(await resp.Content.ReadAsStringAsync());
                Assert.IsFalse(string.IsNullOrWhiteSpace(obj.Value<string>("access_token")));
                Assert.IsTrue(resp.Headers.TryGetValues("Set-Cookie", out var cookies));
                Assert.IsTrue(cookies.Any(c => c.StartsWith(JwtHelper.AuthCookieName + "=", StringComparison.OrdinalIgnoreCase)));
            }
        }

        [TestMethod]
        public async Task Login_StayConnectedTrue_ReturnsTokenAndPersistentCookie()
        {
            using (var resp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/login",
                WexflowServiceFixture.JsonContent(new { username = _fx.SuperAdminUsername, password = _fx.SuperAdminPassword, stayConnected = true })))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);

                var obj = JObject.Parse(await resp.Content.ReadAsStringAsync());
                Assert.IsFalse(string.IsNullOrWhiteSpace(obj.Value<string>("access_token")));
                Assert.IsTrue(resp.Headers.TryGetValues("Set-Cookie", out var cookies));
                Assert.IsTrue(cookies.Any(c => c.StartsWith(JwtHelper.AuthCookieName + "=", StringComparison.OrdinalIgnoreCase)));
            }
        }

        [TestMethod]
        public async Task Logout_ReturnsLoggedOutTrue()
        {
            using (var resp = await _fx.Client.PostAsync($"/{WexflowService.ROOT}/logout", null))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);

                var body = await resp.Content.ReadAsStringAsync();
                StringAssert.Contains(body, "\"logged_out\":true");
            }
        }

        [TestMethod]
        public async Task ValidateToken_ValidAndInvalidUsername()
        {
            using (var okReq = _fx.CreateRequest(HttpMethod.Post, $"validate-token?u={_fx.SuperAdminUsername}", _fx.AdminToken))
            using (var okResp = await _fx.Client.SendAsync(okReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, okResp.StatusCode);
                StringAssert.Contains(await okResp.Content.ReadAsStringAsync(), "\"valid\":true");
            }

            using (var badReq = _fx.CreateRequest(HttpMethod.Post, "validate-token?u=otheruser", _fx.AdminToken))
            using (var badResp = await _fx.Client.SendAsync(badReq))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, badResp.StatusCode);
            }
        }

        [TestMethod]
        public async Task ValidateUser_ReturnsUserForSelf_And401ForMismatch()
        {
            using (var req = _fx.CreateRequest(HttpMethod.Post, $"validate-user?username={_fx.SuperAdminUsername}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);

                var user = JsonConvert.DeserializeObject<Contracts.User>(await resp.Content.ReadAsStringAsync());
                Assert.IsNotNull(user);
                Assert.AreEqual(_fx.SuperAdminUsername, user.Username);
                Assert.AreEqual(Contracts.UserProfile.SuperAdministrator, user.UserProfile);
            }

            using (var badReq = _fx.CreateRequest(HttpMethod.Post, "validate-user?username=otheruser", _fx.AdminToken))
            using (var badResp = await _fx.Client.SendAsync(badReq))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, badResp.StatusCode);
            }
        }

        [TestMethod]
        public async Task VerifyPassword_HandlesEmptyMalformedValidAndInvalidPayloads()
        {
            using (var emptyReq = _fx.CreateRequest(HttpMethod.Post, "verify-password", _fx.AdminToken, WexflowServiceFixture.RawJsonContent("")))
            using (var emptyResp = await _fx.Client.SendAsync(emptyReq))
            {
                Assert.AreEqual(HttpStatusCode.BadRequest, emptyResp.StatusCode);
            }

            using (var badJsonReq = _fx.CreateRequest(HttpMethod.Post, "verify-password", _fx.AdminToken, WexflowServiceFixture.RawJsonContent("{not-json")))
            using (var badJsonResp = await _fx.Client.SendAsync(badJsonReq))
            {
                Assert.AreEqual(HttpStatusCode.BadRequest, badJsonResp.StatusCode);
            }

            using (var okReq = _fx.CreateRequest(HttpMethod.Post, "verify-password", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { username = _fx.SuperAdminUsername, password = _fx.SuperAdminPassword })))
            using (var okResp = await _fx.Client.SendAsync(okReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, okResp.StatusCode);
                Assert.AreEqual("true", (await okResp.Content.ReadAsStringAsync()).Trim());
            }

            using (var wrongReq = _fx.CreateRequest(HttpMethod.Post, "verify-password", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { username = _fx.SuperAdminUsername, password = "incorrect" })))
            using (var wrongResp = await _fx.Client.SendAsync(wrongReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, wrongResp.StatusCode);
                Assert.AreEqual("false", (await wrongResp.Content.ReadAsStringAsync()).Trim());
            }
        }

        [TestMethod]
        public async Task ResetPasswordAndConfirm_InvalidTokenAndShortPasswordReturnBadRequest()
        {
            using (var resetResp = await _fx.Client.PostAsync($"/{WexflowService.ROOT}/reset-password?u=nonexistent_user_123", null))
            {
                Assert.AreEqual(HttpStatusCode.OK, resetResp.StatusCode);
                Assert.AreEqual("true", (await resetResp.Content.ReadAsStringAsync()).Trim());
            }

            using (var shortResp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/confirm-password-reset",
                WexflowServiceFixture.JsonContent(new { token = "some-token", newPassword = "short" })))
            {
                Assert.AreEqual(HttpStatusCode.BadRequest, shortResp.StatusCode);
            }

            using (var confirmResp = await _fx.Client.PostAsync(
                $"/{WexflowService.ROOT}/confirm-password-reset",
                WexflowServiceFixture.JsonContent(new { token = "invalid-token", newPassword = "NewStrongPassword!2026" })))
            {
                Assert.AreEqual(HttpStatusCode.BadRequest, confirmResp.StatusCode);
            }
        }

        [TestMethod]
        public async Task ResetPassword_WithSpoofedHeadersAndNoAdminUrl_DoesNotFailAndReturnsTrue()
        {
            using (var req = new HttpRequestMessage(HttpMethod.Post, $"/{WexflowService.ROOT}/reset-password?u={_fx.SuperAdminUsername}"))
            {
                req.Headers.Add("Referer", "http://attacker.example/forgot-password.html");
                req.Headers.Add("Origin", "http://attacker.example");
                req.Headers.Host = "attacker.example";

                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
                }
            }
        }

        [TestMethod]
        public async Task ConfirmPasswordReset_ValidSingleUseToken_UpdatesPasswordAndRejectsReuse()
        {
            var username = "reset_user_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var oldPassword = "OldStrongPassword!2026";
            var newPassword = "NewStrongPassword!2026";

            WexflowServer.WexflowEngine.InsertUser(
                username,
                oldPassword,
                Core.Db.UserProfile.Restricted,
                $"{username}@wexflow.local");

            try
            {
                var token = AuthRateLimiter.IssuePasswordResetToken(username);

                using (var okResp = await _fx.Client.PostAsync(
                    $"/{WexflowService.ROOT}/confirm-password-reset",
                    WexflowServiceFixture.JsonContent(new { token, newPassword })))
                {
                    Assert.AreEqual(HttpStatusCode.OK, okResp.StatusCode);
                    Assert.AreEqual("true", (await okResp.Content.ReadAsStringAsync()).Trim());
                }

                // Login with new password must succeed
                var loginToken = await _fx.LoginAsync(username, newPassword);
                Assert.IsFalse(string.IsNullOrWhiteSpace(loginToken));

                // Token reuse must fail with 400
                using (var reuseResp = await _fx.Client.PostAsync(
                    $"/{WexflowService.ROOT}/confirm-password-reset",
                    WexflowServiceFixture.JsonContent(new { token, newPassword = "AnotherStrongPassword!2026" })))
                {
                    Assert.AreEqual(HttpStatusCode.BadRequest, reuseResp.StatusCode);
                }
            }
            finally
            {
                WexflowServer.WexflowEngine.DeleteUser(username, newPassword);
            }
        }

        // ============================================================
        // Designer, Validation & ExecutionGraph Endpoints
        // ============================================================

        [TestMethod]
        public async Task DesignerValidationEndpoints_ReturnExpectedResults()
        {
            using (var req = _fx.CreateRequest(HttpMethod.Get, "workflow-id", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.IsTrue(int.TryParse(await resp.Content.ReadAsStringAsync(), out _));
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "is-workflow-id-valid/99999", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "is-cron-expression-valid?e=0%200/5%20*%20*%20*%20?", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "is-cron-expression-valid?e=invalid-cron", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "is-period-valid/00.00:05:00", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                var body = await resp.Content.ReadAsStringAsync();
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode, body);
                Assert.AreEqual("true", body.Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "is-period-valid/not-a-timespan", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "is-xml-workflow-valid", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { xml = _sampleXml })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "is-xml-workflow-valid", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { xml = "<invalid-xml" })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
            }
        }

        [TestMethod]
        public async Task SaveXmlWorkflow_HandlesWrongXmlAndWrongWorkflowId()
        {
            using (var wrongXmlReq = _fx.CreateRequest(HttpMethod.Post, "save-xml", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { workflowId = "99", filePath = "", xml = "<not-a-workflow />" })))
            using (var wrongXmlResp = await _fx.Client.SendAsync(wrongXmlReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, wrongXmlResp.StatusCode);
                var result = JsonConvert.DeserializeObject<SaveResult>(await wrongXmlResp.Content.ReadAsStringAsync());
                Assert.IsNotNull(result);
                Assert.IsFalse(result.Result);
                Assert.IsTrue(result.WrongXml);
            }

            using (var wrongIdReq = _fx.CreateRequest(HttpMethod.Post, "save-xml", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { workflowId = "999", filePath = "", xml = _sampleXml })))
            using (var wrongIdResp = await _fx.Client.SendAsync(wrongIdReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, wrongIdResp.StatusCode);
                var result = JsonConvert.DeserializeObject<SaveResult>(await wrongIdResp.Content.ReadAsStringAsync());
                Assert.IsNotNull(result);
                Assert.IsFalse(result.Result);
                Assert.IsTrue(result.WrongWorkflowId);
            }
        }

        [TestMethod]
        public async Task WorkflowEndpoints_NonexistentWorkflow_ReturnEmptyOrFalse()
        {
            const int missingId = 987654;

            foreach (var url in new[]
            {
                $"workflow?w={missingId}",
                $"job?w={missingId}&i=nonexistent",
                $"xml/{missingId}",
                $"json/{missingId}",
                $"tasks/{missingId}"
            })
            {
                using (var req = _fx.CreateRequest(HttpMethod.Get, url, _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode, $"Expected 200 empty body for GET {url}");
                    Assert.AreEqual(string.Empty, (await resp.Content.ReadAsStringAsync()).Trim(), $"Expected empty body for GET {url}");
                }
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, $"graph-blockly/{missingId}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("<xml />", JsonConvert.DeserializeObject<string>(await resp.Content.ReadAsStringAsync()));
            }

            foreach (var url in new[]
            {
                $"disable/{missingId}",
                $"enable/{missingId}",
                $"delete?w={missingId}"
            })
            {
                using (var req = _fx.CreateRequest(HttpMethod.Post, url, _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode, $"Expected 200 false for POST {url}");
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim(), $"Expected false for POST {url}");
                }
            }
        }

        [TestMethod]
        public async Task TaskMetadataEndpoints_ReturnConfiguredTasks()
        {
            using (var req = _fx.CreateRequest(HttpMethod.Get, "task-names", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                StringAssert.Contains(await resp.Content.ReadAsStringAsync(), "Wait");
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "search-task-names?s=now", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                StringAssert.Contains(await resp.Content.ReadAsStringAsync(), "Now");
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "settings/Wait", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                StringAssert.Contains(await resp.Content.ReadAsStringAsync(), "duration");
            }

            var taskPayload = new
            {
                Id = 6,
                Name = "Wait",
                Description = "Wait 1s",
                IsEnabled = true,
                Settings = new[]
                {
                    new { Name = "duration", Value = "00.00:00:01", Attributes = Array.Empty<object>() }
                }
            };
            using (var req = _fx.CreateRequest(HttpMethod.Post, "task-to-xml", _fx.AdminToken, WexflowServiceFixture.JsonContent(taskPayload)))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                StringAssert.Contains(await resp.Content.ReadAsStringAsync(), "duration");
            }
        }

        [TestMethod]
        public async Task WorkflowLifecycle_SaveXml_SaveJson_Graph_EnableDisable_Delete()
        {
            // Save XML workflow (Workflow_ExecutionGraph.xml, id=43)
            using (var saveXmlReq = _fx.CreateRequest(HttpMethod.Post, "save-xml", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { workflowId = "43", filePath = "", xml = _sampleXml })))
            using (var saveXmlResp = await _fx.Client.SendAsync(saveXmlReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, saveXmlResp.StatusCode);
                var result = JsonConvert.DeserializeObject<SaveResult>(await saveXmlResp.Content.ReadAsStringAsync());
                Assert.IsNotNull(result);
                Assert.IsTrue(result.Result);
            }

            // Existing workflow id must now report false
            using (var req = _fx.CreateRequest(HttpMethod.Get, "is-workflow-id-valid/43", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            // Save JSON workflow (Workflow_ExecutionGraph.json, id=43)
            using (var saveJsonReq = _fx.CreateRequest(HttpMethod.Post, "save", _fx.AdminToken,
                WexflowServiceFixture.RawJsonContent(_sampleJson)))
            using (var saveJsonResp = await _fx.Client.SendAsync(saveJsonReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, saveJsonResp.StatusCode);
                var result = JsonConvert.DeserializeObject<SaveResult>(await saveJsonResp.Content.ReadAsStringAsync());
                Assert.IsNotNull(result);
                Assert.IsTrue(result.Result);
            }

            // Search & GetWorkflow
            using (var req = _fx.CreateRequest(HttpMethod.Get, "search?s=ExecutionGraph", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                StringAssert.Contains(await resp.Content.ReadAsStringAsync(), "Workflow_ExecutionGraph");
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, "search-approval-workflows?s=", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            WorkflowInfo wf;
            using (var req = _fx.CreateRequest(HttpMethod.Get, "workflow?w=43", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                wf = JsonConvert.DeserializeObject<WorkflowInfo>(await resp.Content.ReadAsStringAsync());
                Assert.IsNotNull(wf);
                Assert.AreEqual(43, wf.Id);
            }

            // XML, JSON, Tasks, ExecutionGraph endpoints
            foreach (var endpoint in new[] { "xml/43", "json/43", "tasks/43", "graph/43", "graph-xml/43", "graph-blockly/43", "jobs?w=43" })
            {
                using (var req = _fx.CreateRequest(HttpMethod.Get, endpoint, _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                }
            }

            // Disable & Enable
            using (var req = _fx.CreateRequest(HttpMethod.Post, "disable/43", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "enable/43", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            // Start, Stop, Suspend, Resume, Approve, Reject
            string instanceId;
            using (var req = _fx.CreateRequest(HttpMethod.Post, "start?w=43", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                instanceId = JsonConvert.DeserializeObject<string>(await resp.Content.ReadAsStringAsync());
                Assert.IsFalse(string.IsNullOrWhiteSpace(instanceId));
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, $"job?w=43&i={instanceId}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, $"suspend?w=43&i={instanceId}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, $"resume?w=43&i={instanceId}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, $"stop?w=43&i={instanceId}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "start-with-variables", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new
                {
                    WorkflowId = 43,
                    Variables = new[] { new { Name = "env", Value = "test" } }
                })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                var varInstanceId = JsonConvert.DeserializeObject<string>(await resp.Content.ReadAsStringAsync());
                using (var stopReq = _fx.CreateRequest(HttpMethod.Post, $"stop?w=43&i={varInstanceId}", _fx.AdminToken))
                using (var stopResp = await _fx.Client.SendAsync(stopReq))
                {
                    Assert.IsNotNull(stopResp);
                }
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, $"approve?w=43&i={instanceId}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, $"reject?w=43&i={instanceId}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            // Delete single workflow
            using (var req = _fx.CreateRequest(HttpMethod.Post, "delete?w=43", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }
        }

        [TestMethod]
        public async Task GraphBlockly_SequentialWorkflowWithoutExecutionGraph_ReturnsBlocklyXml()
        {
            const int seqId = 46;
            var sequentialXml =
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>" +
                $"<Workflow xmlns=\"urn:wexflow-schema\" id=\"{seqId}\" name=\"Workflow_Seq46\" description=\"Sequential\">" +
                "<Settings>" +
                "<Setting name=\"launchType\" value=\"trigger\" />" +
                "<Setting name=\"enabled\" value=\"true\" />" +
                "</Settings>" +
                "<Tasks>" +
                "<Task id=\"1\" name=\"Now\" description=\"Now 1\" enabled=\"true\" />" +
                "<Task id=\"2\" name=\"Now\" description=\"Now 2\" enabled=\"true\" />" +
                "</Tasks>" +
                "</Workflow>";

            using (var saveReq = _fx.CreateRequest(HttpMethod.Post, "save-xml", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { workflowId = seqId.ToString(), filePath = "", xml = sequentialXml })))
            using (var saveResp = await _fx.Client.SendAsync(saveReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, saveResp.StatusCode);
            }

            try
            {
                using (var req = _fx.CreateRequest(HttpMethod.Get, $"graph-blockly/{seqId}", _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    var body = JsonConvert.DeserializeObject<string>(await resp.Content.ReadAsStringAsync());
                    StringAssert.Contains(body, "<block type=\"task\"");
                }
            }
            finally
            {
                using (var delReq = _fx.CreateRequest(HttpMethod.Post, $"delete?w={seqId}", _fx.AdminToken))
                using (var delResp = await _fx.Client.SendAsync(delReq))
                {
                    Assert.IsNotNull(delResp);
                }
            }
        }

        [TestMethod]
        public async Task UploadAndDeleteWorkflows_WorkEndToEnd()
        {
            var customXml = _sampleXml.Replace("id=\"43\"", "id=\"44\"").Replace("Workflow_ExecutionGraph", "Workflow_Uploaded44");

            using (var multipart = new MultipartFormDataContent())
            {
                var bytesContent = new ByteArrayContent(Encoding.UTF8.GetBytes(customXml));
                bytesContent.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
                multipart.Add(bytesContent, "file", "Workflow_44.xml");

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    var body = await resp.Content.ReadAsStringAsync();
                    StringAssert.Contains(body, "44");
                }
            }

            var wf = WexflowServer.WexflowEngine.GetWorkflow(44);
            Assert.IsNotNull(wf);

            using (var delReq = _fx.CreateRequest(HttpMethod.Post, "delete-workflows", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { WorkflowsToDelete = new[] { wf.DbId } })))
            using (var delResp = await _fx.Client.SendAsync(delReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, delResp.StatusCode);
                Assert.AreEqual("true", (await delResp.Content.ReadAsStringAsync()).Trim());
            }
        }

        [TestMethod]
        public async Task UploadJsonWorkflow_WorksEndToEnd()
        {
            var jsonObj = JObject.Parse(_sampleJson);
            jsonObj["WorkflowInfo"]["Id"] = 45;
            jsonObj["WorkflowInfo"]["Name"] = "Workflow_UploadedJson45";

            using (var multipart = new MultipartFormDataContent())
            {
                var bytesContent = new ByteArrayContent(Encoding.UTF8.GetBytes(jsonObj.ToString()));
                bytesContent.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                multipart.Add(bytesContent, "file", "Workflow_45.json");

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    var body = await resp.Content.ReadAsStringAsync();
                    StringAssert.Contains(body, "45");
                }
            }

            var wf = WexflowServer.WexflowEngine.GetWorkflow(45);
            Assert.IsNotNull(wf);

            using (var delReq = _fx.CreateRequest(HttpMethod.Post, "delete?w=45", _fx.AdminToken))
            using (var delResp = await _fx.Client.SendAsync(delReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, delResp.StatusCode);
                Assert.AreEqual("true", (await delResp.Content.ReadAsStringAsync()).Trim());
            }
        }

        [TestMethod]
        public async Task UploadAndUploadVersion_InvalidOrMalformedInputs_FailSafely()
        {
            // upload: malformed XML returns false
            using (var multipart = new MultipartFormDataContent())
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes("<Workflow><unclosed>"));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
                multipart.Add(content, "file", "bad.xml");

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                }
            }

            // upload: malformed JSON returns false
            using (var multipart = new MultipartFormDataContent())
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes("{not-valid-json"));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                multipart.Add(content, "file", "bad.json");

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                }
            }

            // upload: whitespace filename returns 400
            using (var multipart = new MultipartFormDataContent())
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes("<Workflow />"));
                content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
                content.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
                {
                    Name = "\"file\"",
                    FileName = "\"   \""
                };
                multipart.Add(content);

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.BadRequest, resp.StatusCode);
                }
            }

            // upload-version: missing recordId returns 400
            using (var multipart = new MultipartFormDataContent())
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes("attachment"));
                content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
                multipart.Add(content, "file", "note.txt");

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload-version", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.BadRequest, resp.StatusCode);
                }
            }

            // upload-version: missing file returns SaveResult with Result = false
            using (var multipart = new MultipartFormDataContent())
            {
                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload-version?r=rec1", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    var result = JsonConvert.DeserializeObject<SaveResult>(await resp.Content.ReadAsStringAsync());
                    Assert.IsNotNull(result);
                    Assert.IsFalse(result.Result);
                }
            }
        }

        // ============================================================
        // Dashboard, Entries & History Endpoints
        // ============================================================

        [TestMethod]
        public async Task DashboardAndHistoryEndpoints_ReturnOk()
        {
            using (var req = _fx.CreateRequest(HttpMethod.Get, "status-count", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                var sc = JsonConvert.DeserializeObject<Contracts.StatusCount>(await resp.Content.ReadAsStringAsync());
                Assert.IsNotNull(sc);
            }

            var nowMs = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds();
            var startMs = DateTimeOffset.UtcNow.AddYears(-1).ToUnixTimeMilliseconds();

            foreach (var url in new[]
            {
                $"entries-count-by-date?s=&from={startMs}&to={nowMs}",
                $"search-entries-by-page-order-by?s=&from={startMs}&to={nowMs}&page=1&entriesCount=10&heo=0",
                "entry-status-date-min",
                "entry-status-date-max",
                "entry-logs?id=nonexistent",
                "entry?w=43",
                $"history-entries-count-by-date?s=&from={startMs}&to={nowMs}",
                $"search-history-entries-by-page-order-by?s=&from={startMs}&to={nowMs}&page=1&entriesCount=10&heo=0",
                "history-entry-status-date-min",
                "history-entry-status-date-max",
                "history-entry-logs?id=nonexistent"
            })
            {
                using (var req = _fx.CreateRequest(HttpMethod.Get, url, _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                }
            }
        }

        // ============================================================
        // Users, Profiles & RBAC
        // ============================================================

        [TestMethod]
        public async Task UsersProfilesAndRbac_WorkEndToEnd()
        {
            var username = "restricted_user_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var password = "Restricted!User2026";

            // Insert restricted user
            using (var req = _fx.CreateRequest(HttpMethod.Post, "insert-user", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new
                {
                    username,
                    password,
                    up = (int)Contracts.UserProfile.Restricted,
                    email = $"{username}@wexflow.local"
                })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            // GetUser, SearchUsers, GetNonRestrictedUsers, SearchAdministrators
            Contracts.User createdUser;
            using (var req = _fx.CreateRequest(HttpMethod.Get, $"user?username={username}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                createdUser = JsonConvert.DeserializeObject<Contracts.User>(await resp.Content.ReadAsStringAsync());
                Assert.IsNotNull(createdUser);
                Assert.AreEqual(username, createdUser.Username);
            }

            foreach (var url in new[] { $"search-users?keyword={username}&uo=0", "non-restricted-users", "search-admins?keyword=&uo=0" })
            {
                using (var req = _fx.CreateRequest(HttpMethod.Get, url, _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                }
            }

            // Restricted user login & RBAC checks
            var userToken = await _fx.LoginAsync(username, password);
            using (var selfReq = _fx.CreateRequest(HttpMethod.Get, $"user?username={username}", userToken))
            using (var selfResp = await _fx.Client.SendAsync(selfReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, selfResp.StatusCode);
            }

            using (var otherUserReq = _fx.CreateRequest(HttpMethod.Get, $"user?username={_fx.SuperAdminUsername}", userToken))
            using (var otherUserResp = await _fx.Client.SendAsync(otherUserReq))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, otherUserResp.StatusCode);
            }

            using (var otherPwdReq = _fx.CreateRequest(HttpMethod.Post, "verify-password", userToken,
                WexflowServiceFixture.JsonContent(new { username = _fx.SuperAdminUsername, password = "wrong" })))
            using (var otherPwdResp = await _fx.Client.SendAsync(otherPwdReq))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, otherPwdResp.StatusCode);
            }

            using (var selfNotifReq = _fx.CreateRequest(HttpMethod.Get, $"has-notifications?a={username}", userToken))
            using (var selfNotifResp = await _fx.Client.SendAsync(selfNotifReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, selfNotifResp.StatusCode);
            }

            using (var adminOnlyReq = _fx.CreateRequest(HttpMethod.Get, "search-users?keyword=&uo=0", userToken))
            using (var adminOnlyResp = await _fx.Client.SendAsync(adminOnlyReq))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, adminOnlyResp.StatusCode);
            }

            using (var saveReq = _fx.CreateRequest(HttpMethod.Post, "save", userToken, WexflowServiceFixture.RawJsonContent(_sampleJson)))
            using (var saveResp = await _fx.Client.SendAsync(saveReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, saveResp.StatusCode);
                Assert.AreEqual("false", (await saveResp.Content.ReadAsStringAsync()).Trim());
            }

            using (var disableReq = _fx.CreateRequest(HttpMethod.Post, "disable/99999", userToken))
            using (var disableResp = await _fx.Client.SendAsync(disableReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, disableResp.StatusCode);
                Assert.AreEqual("false", (await disableResp.Content.ReadAsStringAsync()).Trim());
            }

            using (var enableReq = _fx.CreateRequest(HttpMethod.Post, "enable/99999", userToken))
            using (var enableResp = await _fx.Client.SendAsync(enableReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, enableResp.StatusCode);
                Assert.AreEqual("false", (await enableResp.Content.ReadAsStringAsync()).Trim());
            }

            // Restricted user cannot call batch delete endpoints
            using (var delRecordsReq = _fx.CreateRequest(HttpMethod.Post, "delete-records", userToken,
                WexflowServiceFixture.JsonContent(new[] { "nonexistent-record-id" })))
            using (var delRecordsResp = await _fx.Client.SendAsync(delRecordsReq))
            {
                Assert.AreEqual(HttpStatusCode.Unauthorized, delRecordsResp.StatusCode);
            }

            using (var delWorkflowsReq = _fx.CreateRequest(HttpMethod.Post, "delete-workflows", userToken,
                WexflowServiceFixture.JsonContent(new { WorkflowsToDelete = new[] { "nonexistent-wf-db-id" } })))
            using (var delWorkflowsResp = await _fx.Client.SendAsync(delWorkflowsReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, delWorkflowsResp.StatusCode);
                Assert.AreEqual("false", (await delWorkflowsResp.Content.ReadAsStringAsync()).Trim());
            }

            // SaveUserWorkflows & GetUserWorkflows
            using (var req = _fx.CreateRequest(HttpMethod.Post, "save-user-workflows", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { UserId = createdUser.Id, UserWorkflows = Array.Empty<object>() })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, $"user-workflows?u={createdUser.Id}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            // Update user & update username/email/profile
            using (var req = _fx.CreateRequest(HttpMethod.Post, "update-username-email-user-profile", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new
                {
                    userId = createdUser.Id,
                    username,
                    email = $"{username}.updated@wexflow.local",
                    up = (int)Contracts.UserProfile.Restricted
                })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "update-user", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new
                {
                    userId = createdUser.Id,
                    username,
                    password,
                    email = $"{username}.updated@wexflow.local",
                    up = (int)Contracts.UserProfile.Restricted
                })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            // Delete user
            using (var req = _fx.CreateRequest(HttpMethod.Post, "delete-user", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { username, password })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }
        }

        [TestMethod]
        public async Task AdministratorRbac_RestrictsSuperAdminAndUnassignedWorkflowActions()
        {
            var stdAdminUsername = "std_admin_" + Guid.NewGuid().ToString("N").Substring(0, 6);
            var stdAdminPassword = "StdAdmin!Password2026";
            const int wfId = 47;

            // Create standard Administrator
            WexflowServer.WexflowEngine.InsertUser(
                stdAdminUsername,
                stdAdminPassword,
                Core.Db.UserProfile.Administrator,
                $"{stdAdminUsername}@wexflow.local");

            var stdAdmin = WexflowServer.WexflowEngine.GetUser(stdAdminUsername);
            var superAdmin = WexflowServer.WexflowEngine.GetUser(_fx.SuperAdminUsername);
            var wfXml = _sampleXml.Replace("id=\"43\"", $"id=\"{wfId}\"").Replace("Workflow_ExecutionGraph", "Workflow_Rbac47");

            using (var saveWfReq = _fx.CreateRequest(HttpMethod.Post, "save-xml", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { workflowId = wfId.ToString(), filePath = "", xml = wfXml })))
            using (var saveWfResp = await _fx.Client.SendAsync(saveWfReq))
            {
                Assert.AreEqual(HttpStatusCode.OK, saveWfResp.StatusCode);
            }

            try
            {
                var stdAdminToken = await _fx.LoginAsync(stdAdminUsername, stdAdminPassword);

                // SuperAdmin-only endpoints must return 401
                using (var req = _fx.CreateRequest(HttpMethod.Post, "insert-user", stdAdminToken,
                    WexflowServiceFixture.JsonContent(new { username = "blocked_u", password = "Password!2026", up = (int)Contracts.UserProfile.Restricted, email = "b@wexflow.local" })))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                using (var req = _fx.CreateRequest(HttpMethod.Post, "save-user-workflows", stdAdminToken,
                    WexflowServiceFixture.JsonContent(new { UserId = stdAdmin.GetDbId(), UserWorkflows = Array.Empty<object>() })))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                using (var req = _fx.CreateRequest(HttpMethod.Get, $"user-workflows?u={stdAdmin.GetDbId()}", stdAdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                // Cannot promote self to SuperAdministrator or modify/delete SuperAdministrator
                using (var req = _fx.CreateRequest(HttpMethod.Post, "update-user", stdAdminToken,
                    WexflowServiceFixture.JsonContent(new { userId = stdAdmin.GetDbId(), username = stdAdminUsername, password = stdAdminPassword, up = (int)Contracts.UserProfile.SuperAdministrator, email = "a@wexflow.local" })))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                using (var req = _fx.CreateRequest(HttpMethod.Post, "update-username-email-user-profile", stdAdminToken,
                    WexflowServiceFixture.JsonContent(new { userId = superAdmin.GetDbId(), username = _fx.SuperAdminUsername, email = "hacked@wexflow.local", up = (int)Contracts.UserProfile.Restricted })))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                using (var req = _fx.CreateRequest(HttpMethod.Post, "delete-user", stdAdminToken,
                    WexflowServiceFixture.JsonContent(new { username = _fx.SuperAdminUsername, password = "wrong" })))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                // Cannot access or control unassigned workflow
                using (var req = _fx.CreateRequest(HttpMethod.Get, $"workflow?w={wfId}", stdAdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                using (var req = _fx.CreateRequest(HttpMethod.Post, $"start?w={wfId}", stdAdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                using (var req = _fx.CreateRequest(HttpMethod.Post, $"disable/{wfId}", stdAdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                using (var req = _fx.CreateRequest(HttpMethod.Post, $"enable/{wfId}", stdAdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                var wfJson = JObject.Parse(_sampleJson);
                wfJson["WorkflowInfo"]["Id"] = wfId;
                using (var req = _fx.CreateRequest(HttpMethod.Post, "save", stdAdminToken, WexflowServiceFixture.RawJsonContent(wfJson.ToString())))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                using (var req = _fx.CreateRequest(HttpMethod.Post, $"delete?w={wfId}", stdAdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                }

                // Batch delete-workflows must not delete an unassigned workflow
                var unassignedWf = WexflowServer.WexflowEngine.GetWorkflow(wfId);
                Assert.IsNotNull(unassignedWf);
                using (var req = _fx.CreateRequest(HttpMethod.Post, "delete-workflows", stdAdminToken,
                    WexflowServiceFixture.JsonContent(new { WorkflowsToDelete = new[] { unassignedWf.DbId } })))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.IsNotNull(WexflowServer.WexflowEngine.GetWorkflow(wfId));
                }
            }
            finally
            {
                using (var delWfReq = _fx.CreateRequest(HttpMethod.Post, $"delete?w={wfId}", _fx.AdminToken))
                using (var delWfResp = await _fx.Client.SendAsync(delWfReq))
                {
                    Assert.IsNotNull(delWfResp);
                }

                WexflowServer.WexflowEngine.DeleteUser(stdAdminUsername, stdAdminPassword);
            }
        }

        // ============================================================
        // Records, File Upload/Download & Path Traversal Guard
        // ============================================================

        [TestMethod]
        public async Task RecordsAndVersionFiles_WorkAndBlockPathTraversal()
        {
            var outsideFile = Path.Combine(Path.GetTempPath(), $"outside_secret_{Guid.NewGuid():N}.txt");
            File.WriteAllText(outsideFile, "do not delete");

            try
            {
                // DownloadFile: missing p -> 400
                using (var req = _fx.CreateRequest(HttpMethod.Get, "download-file", _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.BadRequest, resp.StatusCode);
                }

                // DownloadFile: outside allowed directory -> 401
                using (var req = _fx.CreateRequest(HttpMethod.Get, $"download-file?p={Uri.EscapeDataString(outsideFile)}", _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                // DownloadFile: nonexistent file inside allowed directory -> 404
                var missingInside = Path.Combine(_fx.RecordsTempFolder, "does-not-exist.txt");
                using (var req = _fx.CreateRequest(HttpMethod.Get, $"download-file?p={Uri.EscapeDataString(missingInside)}", _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.NotFound, resp.StatusCode);
                }

                // DeleteTempVersionFile traversal guard must return false and keep file
                using (var req = _fx.CreateRequest(HttpMethod.Post, $"delete-temp-version-file?p={Uri.EscapeDataString(outsideFile)}", _fx.AdminToken))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.AreEqual("false", (await resp.Content.ReadAsStringAsync()).Trim());
                    Assert.IsTrue(File.Exists(outsideFile));
                }

                // DeleteTempVersionFiles traversal guard must leave outside file intact
                using (var req = _fx.CreateRequest(HttpMethod.Post, "delete-temp-version-files", _fx.AdminToken,
                    WexflowServiceFixture.JsonContent(new { Versions = new[] { new { FilePath = outsideFile } } })))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    Assert.IsTrue(File.Exists(outsideFile));
                }
            }
            finally
            {
                if (File.Exists(outsideFile))
                {
                    File.Delete(outsideFile);
                }
            }

            // UploadVersion
            SaveResult uploadResult;
            using (var multipart = new MultipartFormDataContent())
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes("sample record attachment"));
                content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
                multipart.Add(content, "file", "test-attachment.txt");

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload-version?r=rec1", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    uploadResult = JsonConvert.DeserializeObject<SaveResult>(await resp.Content.ReadAsStringAsync());
                    Assert.IsNotNull(uploadResult);
                    Assert.IsTrue(uploadResult.Result);
                }
            }

            // DownloadFile for valid uploaded temp file
            using (var req = _fx.CreateRequest(HttpMethod.Get, $"download-file?p={Uri.EscapeDataString(uploadResult.FilePath)}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("sample record attachment", await resp.Content.ReadAsStringAsync());
            }

            // DeleteTempVersionFile
            using (var req = _fx.CreateRequest(HttpMethod.Post, $"delete-temp-version-file?p={Uri.EscapeDataString(uploadResult.FilePath)}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            // Upload second temp file & delete via DeleteTempVersionFiles (non-empty list)
            SaveResult uploadResult2;
            using (var multipart = new MultipartFormDataContent())
            {
                var content = new ByteArrayContent(Encoding.UTF8.GetBytes("batch delete attachment"));
                content.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
                multipart.Add(content, "file", "test-attachment-2.txt");

                using (var req = _fx.CreateRequest(HttpMethod.Post, "upload-version?r=rec2", _fx.AdminToken, multipart))
                using (var resp = await _fx.Client.SendAsync(req))
                {
                    Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                    uploadResult2 = JsonConvert.DeserializeObject<SaveResult>(await resp.Content.ReadAsStringAsync());
                    Assert.IsNotNull(uploadResult2);
                    Assert.IsTrue(uploadResult2.Result);
                }
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "delete-temp-version-files", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new { Versions = new[] { new { FilePath = uploadResult2.FilePath } } })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
                Assert.IsFalse(File.Exists(uploadResult2.FilePath));
            }

            // SaveRecord (insert)
            var nowFormatted = DateTime.Now.ToString("dd-MM-yyyy HH:mm:ss");
            using (var req = _fx.CreateRequest(HttpMethod.Post, "save-record", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new
                {
                    Id = "-1",
                    Name = "IntegrationTestRecord",
                    Description = "Test description",
                    StartDate = nowFormatted,
                    EndDate = nowFormatted,
                    Comments = "test comment",
                    Approved = false,
                    ManagerComments = "",
                    ModifiedBy = "",
                    ModifiedOn = "",
                    CreatedBy = _fx.SuperAdminUsername,
                    CreatedOn = nowFormatted,
                    AssignedTo = _fx.SuperAdminUsername,
                    AssignedOn = nowFormatted,
                    Versions = Array.Empty<object>()
                })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            Contracts.Record[] records;
            using (var req = _fx.CreateRequest(HttpMethod.Get, "search-records?s=IntegrationTestRecord", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                records = JsonConvert.DeserializeObject<Contracts.Record[]>(await resp.Content.ReadAsStringAsync());
                Assert.IsTrue(records.Length > 0);
            }

            // SaveRecord (update existing record)
            var existingRecord = records[0];
            using (var req = _fx.CreateRequest(HttpMethod.Post, "save-record", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(new
                {
                    Id = existingRecord.Id,
                    Name = "IntegrationTestRecord",
                    Description = "Updated description",
                    StartDate = nowFormatted,
                    EndDate = nowFormatted,
                    Comments = "updated comment",
                    Approved = true,
                    ManagerComments = "looks good",
                    ModifiedBy = _fx.SuperAdminUsername,
                    ModifiedOn = nowFormatted,
                    CreatedBy = _fx.SuperAdminUsername,
                    CreatedOn = nowFormatted,
                    AssignedTo = _fx.SuperAdminUsername,
                    AssignedOn = nowFormatted,
                    Versions = Array.Empty<object>()
                })))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, $"records-created-by?c={_fx.SuperAdminUsername}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, $"search-records-created-by-or-assigned-to?s=IntegrationTestRecord&c={_fx.SuperAdminUsername}&a={_fx.SuperAdminUsername}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "delete-records", _fx.AdminToken,
                WexflowServiceFixture.JsonContent(records.Select(r => r.Id).ToArray())))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }
        }

        // ============================================================
        // Notifications
        // ============================================================

        [TestMethod]
        public async Task Notifications_WorkEndToEnd()
        {
            var message = "TestNotification_" + Guid.NewGuid().ToString("N");

            using (var req = _fx.CreateRequest(HttpMethod.Post, $"notify?a={_fx.SuperAdminUsername}&m={Uri.EscapeDataString(message)}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Get, $"has-notifications?a={_fx.SuperAdminUsername}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            Contracts.Notification[] notifications;
            using (var req = _fx.CreateRequest(HttpMethod.Get, $"search-notifications?a={_fx.SuperAdminUsername}&s={Uri.EscapeDataString(message)}", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                notifications = JsonConvert.DeserializeObject<Contracts.Notification[]>(await resp.Content.ReadAsStringAsync());
                Assert.AreEqual(1, notifications.Length);
            }

            var ids = notifications.Select(n => n.Id).ToArray();

            using (var req = _fx.CreateRequest(HttpMethod.Post, "mark-notifications-as-read", _fx.AdminToken, WexflowServiceFixture.JsonContent(ids)))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "mark-notifications-as-unread", _fx.AdminToken, WexflowServiceFixture.JsonContent(ids)))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "notify-approvers?r=nonexistent&m=hello", _fx.AdminToken))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
            }

            using (var req = _fx.CreateRequest(HttpMethod.Post, "delete-notifications", _fx.AdminToken, WexflowServiceFixture.JsonContent(ids)))
            using (var resp = await _fx.Client.SendAsync(req))
            {
                Assert.AreEqual(HttpStatusCode.OK, resp.StatusCode);
                Assert.AreEqual("true", (await resp.Content.ReadAsStringAsync()).Trim());
            }
        }
    }
}
