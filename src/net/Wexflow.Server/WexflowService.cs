using Nancy;
using Nancy.Cookies;
using Nancy.Extensions;
using Nancy.IO;
using Nancy.Responses;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Configuration;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using System.Xml.XPath;
using Wexflow.Core;
using Wexflow.Core.Auth;
using Wexflow.Core.Db;
using Wexflow.Core.ExecutionGraph.Flowchart;
using Wexflow.Server.Contracts;
using LaunchType = Wexflow.Server.Contracts.LaunchType;
using StatusCount = Wexflow.Server.Contracts.StatusCount;
using User = Wexflow.Server.Contracts.User;
using UserProfile = Wexflow.Server.Contracts.UserProfile;

namespace Wexflow.Server
{
    public sealed class WexflowService : NancyModule
    {
        public static string ROOT = "api/v1";
        private static readonly XNamespace Xn = "urn:wexflow-schema";

        private readonly int _jwtExpireAtMinutes;

        public WexflowService()
        {
            //
            // Config
            //
            _jwtExpireAtMinutes = int.TryParse(ConfigurationManager.AppSettings["JwtExpireAtMinutes"], out var res)
                ? res
                : 1440;

            //
            // Index
            //
            Get("/", _ => Response.AsRedirect("/index.html"));
            Get("/swagger-ui", _ => Response.AsRedirect("/swagger-ui/index.html"));
            Get("/swagger", _ => Response.AsRedirect("/swagger-ui"));

            //
            // Greeting
            //
            Hello();

            //
            // Auth
            //
            Login();
            Logout();
            ValidateToken();
            ValidateUser();
            VerifyPassword();

            //
            // Dashboard
            //
            GetStatusCount();
            GetEntriesCountByDate();
            SearchEntriesByPageOrderBy();
            GetEntryStatusDateMin();
            GetEntryStatusDateMax();
            GetEntryLogs();
            GetEntry();

            //
            // Records
            //
            UploadVersion();
            DeleteTempVersionFile();
            DeleteTempVersionFiles();
            DownloadFile();
            SaveRecord();
            DeleteRecords();
            SearchRecords();
            GetRecordsCreatedBy();
            SearchRecordsCreatedByOrAssignedTo();

            //
            // Manager
            //
            Search();
            GetWorkflow();
            GetJob();
            GetJobs();
            StartWorkflow();
            StartWorkflowWithVariables();
            StopWorkflow();
            SuspendWorkflow();
            ResumeWorkflow();

            //
            // Approval
            //
            SearchApprovalWorkflows();
            ApproveWorkflow();
            RejectWorkflow();

            //
            // Designer
            // 
            GetTasks();
            GetWorkflowXml();
            GetWorkflowJson();
            GetTaskNames();
            SearchTaskNames();
            GetSettings();
            GetTaskXml();
            IsWorkflowIdValid();
            IsCronExpressionValid();
            IsPeriodValid();
            IsXmlWorkflowValid();
            GetNewWorkflowId();
            SaveXmlWorkflow();
            SaveWorkflow();
            DisableWorkflow();
            EnableWorkflow();
            DeleteWorkflow();
            DeleteWorkflows();
            GetExecutionGraph();
            GetExecutionGraphAsXml();
            GetExecutionGraphAsBlockly();
            UploadWorkflow();

            //
            // History
            //
            GetHistoryEntriesCountByDate();
            SearchHistoryEntriesByPageOrderBy();
            GetHistoryEntryStatusDateMin();
            GetHistoryEntryStatusDateMax();
            GetHistoryEntryLogs();

            //
            // Users
            //
            GetUser();
            SearchUsers();
            GetNonRestrictedUsers();
            InsertUser();
            UpdateUser();
            UpdateUsernameAndEmailAndUserProfile();
            DeleteUser();
            ResetPassword();
            ConfirmPasswordReset();

            //
            // Profiles
            //
            SearchAdministrators();
            GetUserWorkflows();
            SaveUserWorkflows();

            //
            // Notifications
            //
            HasNotifications();
            MarkNotificationsAsRead();
            MarkNotificationsAsUnread();
            DeleteNotifications();
            SearchNotifications();
            Notify();
            NotifyApprovers();
        }

        private static string GetPattern(string pattern) => $"/{ROOT}/{pattern}";

        private static Core.Db.User GetAuthenticatedUser(NancyContext context)
        {
            var username = context.CurrentUser?.Identity?.Name;
            if (string.IsNullOrWhiteSpace(username))
            {
                return null;
            }
            return WexflowServer.WexflowEngine.GetUser(username);
        }

        private static bool IsAdmin(Core.Db.User user)
        {
            return user != null &&
                (user.UserProfile == Core.Db.UserProfile.SuperAdministrator ||
                 user.UserProfile == Core.Db.UserProfile.Administrator);
        }

        private static bool IsAuthorizedForWorkflow(Core.Db.User user, Core.Workflow wf)
        {
            if (user == null || wf == null)
            {
                return false;
            }
            if (user.UserProfile == Core.Db.UserProfile.SuperAdministrator)
            {
                return true;
            }
            if (user.UserProfile == Core.Db.UserProfile.Administrator)
            {
                return WexflowServer.WexflowEngine.CheckUserWorkflow(user.GetDbId(), wf.DbId);
            }
            return false;
        }

        private static bool IsPathUnderDirectory(string path, string rootDir)
        {
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(rootDir))
            {
                return false;
            }
            var fullPath = Path.GetFullPath(path);
            var fullRoot = Path.GetFullPath(rootDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Returns a JSON message confirming the service is running.
        /// </summary>
        private void Hello()
        {
            Get(GetPattern("hello"), args =>
            {
                var resStr = JsonConvert.SerializeObject(new { message = "Wexflow Service is running..." });
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Login with username and password. Returns a JWT token if successful.
        /// </summary>
        private void Login()
        {
            Post(GetPattern("login"), args =>
            {
                var json = RequestStream.FromStream(Request.Body).AsString();

                var o = JObject.Parse(json);
                var username = o.Value<string>("username");
                var password = o.Value<string>("password");
                var stayConnected = o.Value<bool>("stayConnected");
                var clientIp = AuthRateLimiter.GetClientIp(Request);

                if (AuthRateLimiter.IsLoginBlocked(username, clientIp, out var retryAfterSeconds))
                {
                    return Response.AsJson(new { error = "Too many login attempts. Please try again later." }, (Nancy.HttpStatusCode)429)
                        .WithHeader("Retry-After", retryAfterSeconds.ToString(CultureInfo.InvariantCulture));
                }

                if (!string.IsNullOrWhiteSpace(username) && !string.IsNullOrWhiteSpace(password))
                {
                    var user = WexflowServer.WexflowEngine.GetUser(username);
                    if (user != null && PasswordHasher.VerifyPassword(password, user.Password))
                    {
                        AuthRateLimiter.ResetLoginAttempts(username, clientIp);

                        var token = JwtHelper.GenerateToken(username, _jwtExpireAtMinutes, stayConnected);

                        var expireMinutes = int.TryParse(ConfigurationManager.AppSettings["JwtExpireAtMinutes"], out var res) ? res : 1440;
                        var https = bool.TryParse(ConfigurationManager.AppSettings["HTTPS"], out var httpsRes) && httpsRes;

                        var cookie = new NancyCookie(
                            JwtHelper.AuthCookieName,
                            token,
                            httpOnly: true,
                            secure: https,
                            expires: stayConnected
                            ? DateTime.UtcNow.AddYears(1)
                            : DateTime.UtcNow.AddMinutes(expireMinutes)
                            );

                        var response = Response.AsJson(new { access_token = token });
                        response.WithCookie(cookie);

                        return response;
                    }
                }

                AuthRateLimiter.RecordFailedLogin(username, clientIp);
                return Nancy.HttpStatusCode.Unauthorized;
            });
        }

        /// <summary>
        /// Logout.
        /// </summary>
        private void Logout()
        {
            Post(GetPattern("logout"), args =>
            {
                var https = bool.TryParse(ConfigurationManager.AppSettings["HTTPS"], out var httpsRes) && httpsRes;

                var response = Response.AsJson(new { logged_out = true });

                var expiredCookie = new NancyCookie(
                    JwtHelper.AuthCookieName,
                    string.Empty,
                    httpOnly: true,
                    secure: https,
                    expires: DateTime.UtcNow.AddDays(-1)
                    );

                response.WithCookie(expiredCookie);
                response.StatusCode = Nancy.HttpStatusCode.OK;

                return response;
            });
        }

        /// <summary>
        /// Validates JWT token.
        /// </summary>
        private void ValidateToken()
        {
            Post(GetPattern("validate-token"), args =>
            {
                var username = Request.Query["u"].ToString();
                var identity = Context.CurrentUser?.Identity;

                if (identity != null && identity.IsAuthenticated && string.Equals(identity.Name, username, StringComparison.OrdinalIgnoreCase))
                {
                    return Response.AsJson(new { valid = true });
                }
                else
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }
            });
        }

        /// <summary>
        /// Validates user.
        /// </summary>
        private void ValidateUser()
        {
            Post(GetPattern("validate-user"), args =>
            {
                var username = Request.Query["username"].ToString();
                var identity = Context.CurrentUser?.Identity;

                if (identity != null && identity.IsAuthenticated && string.Equals(identity.Name, username, StringComparison.OrdinalIgnoreCase))
                {
                    var user = WexflowServer.WexflowEngine.GetUser(username);
                    var dateTimeFormat = WexflowServer.Config["DateTimeFormat"];

                    if (user != null)
                    {
                        var u = new User
                        {
                            Id = user.GetDbId(),
                            Username = user.Username,
                            UserProfile = (UserProfile)(int)user.UserProfile,
                            Email = user.Email,
                            CreatedOn = user.CreatedOn.ToString(dateTimeFormat),
                            ModifiedOn = user.ModifiedOn.ToString(dateTimeFormat)
                        };

                        var uStr = JsonConvert.SerializeObject(u);
                        var uBytes = Encoding.UTF8.GetBytes(uStr);

                        return new Response
                        {
                            ContentType = "application/json",
                            Contents = s => s.Write(uBytes, 0, uBytes.Length)
                        };
                    }
                }

                return Nancy.HttpStatusCode.Unauthorized;
            });
        }

        /// <summary>
        /// Verifies user password.
        /// </summary>
        private void VerifyPassword()
        {
            Post(GetPattern("verify-password"), args =>
            {
                var caller = GetAuthenticatedUser(Context);
                if (caller == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var json = RequestStream.FromStream(Request.Body).AsString();
                if (string.IsNullOrWhiteSpace(json))
                {
                    return Nancy.HttpStatusCode.BadRequest;
                }

                JObject o;
                try
                {
                    o = JObject.Parse(json);
                }
                catch (JsonReaderException)
                {
                    return Nancy.HttpStatusCode.BadRequest;
                }

                var username = o.Value<string>("username");
                var password = o.Value<string>("password");

                if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                {
                    return Nancy.HttpStatusCode.BadRequest;
                }

                var isSelf = string.Equals(caller.Username, username, StringComparison.OrdinalIgnoreCase);
                if (!isSelf && !IsAdmin(caller))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var clientIp = AuthRateLimiter.GetClientIp(Request);
                if (AuthRateLimiter.IsLoginBlocked(username, clientIp, out var retryAfterSeconds))
                {
                    return Response.AsJson(false, (Nancy.HttpStatusCode)429)
                        .WithHeader("Retry-After", retryAfterSeconds.ToString(CultureInfo.InvariantCulture));
                }

                var user = WexflowServer.WexflowEngine.GetUser(username);
                var res = false;

                if (user != null)
                {
                    res = Db.VerifyPassword(password, user.Password);
                }

                if (res)
                {
                    AuthRateLimiter.ResetLoginAttempts(username, clientIp);
                }
                else
                {
                    AuthRateLimiter.RecordFailedLogin(username, clientIp);
                }

                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Search for workflows.
        /// </summary>
        private void Search()
        {
            Get(GetPattern("search"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keywordToUpper = Request.Query["s"].ToString().ToUpper();
                var workflows = Array.Empty<WorkflowInfo>();

                if (user.UserProfile == Core.Db.UserProfile.SuperAdministrator)
                {
                    workflows = WexflowServer.WexflowEngine.Workflows
                        .ToList()
                        .Where(wf =>
                                wf.Name.ToUpper().Contains(keywordToUpper)
                                || wf.Description.ToUpper().Contains(keywordToUpper)
                                || wf.Id.ToString().Contains(keywordToUpper))
                        .Select(wf => new WorkflowInfo(wf.DbId, wf.Id, wf.InstanceId, wf.Name, wf.FilePath,
                            (LaunchType)wf.LaunchType, wf.IsEnabled, wf.IsApproval, wf.EnableParallelJobs, wf.IsWaitingForApproval, wf.Description, wf.IsRunning, wf.IsPaused,
                            wf.Period.ToString(@"dd\.hh\:mm\:ss"), wf.CronExpression,
                            wf.IsExecutionGraphEmpty
                           , wf.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                           , wf.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                           , wf.RetryCount
                           , wf.RetryTimeout
                           , wf.JobStatus
                           )
                        )
                        .ToArray();
                }
                else if (user.UserProfile == Core.Db.UserProfile.Administrator)
                {
                    workflows = WexflowServer.WexflowEngine.GetUserWorkflows(user.GetDbId())
                                            .ToList()
                                            .Where(wf =>
                                                wf.Name.ToUpper().Contains(keywordToUpper)
                                                || wf.Description.ToUpper().Contains(keywordToUpper)
                                                || wf.Id.ToString().Contains(keywordToUpper))
                                            .Select(wf => new WorkflowInfo(wf.DbId, wf.Id, wf.InstanceId, wf.Name, wf.FilePath,
                                                (LaunchType)wf.LaunchType, wf.IsEnabled, wf.IsApproval, wf.EnableParallelJobs, wf.IsWaitingForApproval, wf.Description, wf.IsRunning, wf.IsPaused,
                                                wf.Period.ToString(@"dd\.hh\:mm\:ss"), wf.CronExpression,
                                                wf.IsExecutionGraphEmpty
                                               , wf.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                                               , wf.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                                               , wf.RetryCount
                                               , wf.RetryTimeout
                                               , wf.JobStatus
                                               )
                                            )
                                            .ToArray();
                }

                var workflowsStr = JsonConvert.SerializeObject(workflows);
                var workflowsBytes = Encoding.UTF8.GetBytes(workflowsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(workflowsBytes, 0, workflowsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Search for approval workflows.
        /// </summary>
        private void SearchApprovalWorkflows()
        {
            Get(GetPattern("search-approval-workflows"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keywordToUpper = Request.Query["s"].ToString().ToUpper();
                var workflows = Array.Empty<WorkflowInfo>();

                if (user.UserProfile == Core.Db.UserProfile.SuperAdministrator)
                {
                    workflows = WexflowServer.WexflowEngine.Workflows
                        .ToList()
                        .Where(wf =>
                            wf.IsApproval &&
                            (wf.Name.ToUpper().Contains(keywordToUpper)
                            || wf.Description.ToUpper().Contains(keywordToUpper)
                            || wf.Id.ToString().Contains(keywordToUpper)))
                        .Select(wf => new WorkflowInfo(wf.DbId, wf.Id, wf.InstanceId, wf.Name, wf.FilePath,
                            (LaunchType)wf.LaunchType, wf.IsEnabled, wf.IsApproval, wf.EnableParallelJobs, wf.IsWaitingForApproval, wf.Description, wf.IsRunning, wf.IsPaused,
                            wf.Period.ToString(@"dd\.hh\:mm\:ss"), wf.CronExpression,
                            wf.IsExecutionGraphEmpty
                           , wf.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                           , wf.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                           , wf.RetryCount
                           , wf.RetryTimeout
                           , wf.JobStatus
                           )
                        )
                        .ToArray();
                }
                else if (user.UserProfile == Core.Db.UserProfile.Administrator)
                {
                    workflows = WexflowServer.WexflowEngine.GetUserWorkflows(user.GetDbId())
                                            .ToList()
                                            .Where(wf =>
                                                wf.IsApproval &&
                                                (wf.Name.ToUpper().Contains(keywordToUpper)
                                                || wf.Description.ToUpper().Contains(keywordToUpper)
                                                || wf.Id.ToString().Contains(keywordToUpper)))
                                            .Select(wf => new WorkflowInfo(wf.DbId, wf.Id, wf.InstanceId, wf.Name, wf.FilePath,
                                                (LaunchType)wf.LaunchType, wf.IsEnabled, wf.IsApproval, wf.EnableParallelJobs, wf.IsWaitingForApproval, wf.Description, wf.IsRunning, wf.IsPaused,
                                                wf.Period.ToString(@"dd\.hh\:mm\:ss"), wf.CronExpression,
                                                wf.IsExecutionGraphEmpty
                                               , wf.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                                               , wf.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                                               , wf.RetryCount
                                               , wf.RetryTimeout
                                               , wf.JobStatus
                                               ))
                                            .ToArray();
                }

                var workflowsStr = JsonConvert.SerializeObject(workflows);
                var workflowsBytes = Encoding.UTF8.GetBytes(workflowsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(workflowsBytes, 0, workflowsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns a workflow from its id.
        /// </summary>
        private void GetWorkflow()
        {
            Get(GetPattern("workflow"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int id = int.Parse(Request.Query["w"].ToString());

                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow(id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var workflow = new WorkflowInfo(wf.DbId, wf.Id, wf.InstanceId, wf.Name, wf.FilePath, (LaunchType)wf.LaunchType, wf.IsEnabled, wf.IsApproval, wf.EnableParallelJobs, wf.IsWaitingForApproval, wf.Description,
                        wf.IsRunning, wf.IsPaused, wf.Period.ToString(@"dd\.hh\:mm\:ss"), wf.CronExpression,
                        wf.IsExecutionGraphEmpty
                        , wf.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                        , wf.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                        , wf.RetryCount
                        , wf.RetryTimeout
                        , wf.JobStatus
                        );

                    var workflowStr = JsonConvert.SerializeObject(workflow);
                    var workflowBytes = Encoding.UTF8.GetBytes(workflowStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(workflowBytes, 0, workflowBytes.Length)
                    };
                }

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Returns a job from a workflow id and an instance id.
        /// </summary>
        private void GetJob()
        {
            Get(GetPattern("job"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int id = int.Parse(Request.Query["w"].ToString());
                string jobId = Request.Query["i"].ToString();

                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow(id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    if (jobId != wf.InstanceId.ToString())
                    {
                        wf = wf.Jobs.Where(j => j.Key.ToString() == jobId).Select(j => j.Value).FirstOrDefault();
                    }

                    if (wf != null)
                    {
                        var workflow = new WorkflowInfo(wf.DbId, wf.Id, wf.InstanceId, wf.Name, wf.FilePath, (LaunchType)wf.LaunchType, wf.IsEnabled, wf.IsApproval, wf.EnableParallelJobs, wf.IsWaitingForApproval, wf.Description,
                            wf.IsRunning, wf.IsPaused, wf.Period.ToString(@"dd\.hh\:mm\:ss"), wf.CronExpression,
                            wf.IsExecutionGraphEmpty
                            , wf.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                            , wf.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                            , wf.RetryCount
                            , wf.RetryTimeout
                            , wf.JobStatus
                            );

                        var workflowStr = JsonConvert.SerializeObject(workflow);
                        var workflowBytes = Encoding.UTF8.GetBytes(workflowStr);

                        return new Response
                        {
                            ContentType = "application/json",
                            Contents = s => s.Write(workflowBytes, 0, workflowBytes.Length)
                        };
                    }
                }

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Returns jobs from a workflow id.
        /// </summary>
        private void GetJobs()
        {
            Get(GetPattern("jobs"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int id = int.Parse(Request.Query["w"].ToString());

                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow(id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var jobs = wf.Jobs.Select(j => j.Value).Select(
                        w => new WorkflowInfo(w.DbId, w.Id, w.InstanceId, w.Name, w.FilePath, (LaunchType)w.LaunchType, w.IsEnabled, w.IsApproval, w.EnableParallelJobs, w.IsWaitingForApproval, w.Description,
                            w.IsRunning, w.IsPaused, w.Period.ToString(@"dd\.hh\:mm\:ss"), w.CronExpression,
                            w.IsExecutionGraphEmpty
                            , w.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                            , w.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                            , wf.RetryCount
                            , wf.RetryTimeout
                            , wf.JobStatus
                            ));

                    var jobsStr = JsonConvert.SerializeObject(jobs);
                    var jobsBytes = Encoding.UTF8.GetBytes(jobsStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(jobsBytes, 0, jobsBytes.Length)
                    };
                }

                var emptyJobsStr = JsonConvert.SerializeObject(Array.Empty<WorkflowInfo>());
                var emptyJobsBytes = Encoding.UTF8.GetBytes(emptyJobsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(emptyJobsBytes, 0, emptyJobsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Starts a workflow.
        /// </summary>
        private void StartWorkflow()
        {
            Post(GetPattern("start"), async args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int workflowId = int.Parse(Request.Query["w"].ToString());
                var workflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                if (workflow == null || !IsAuthorizedForWorkflow(user, workflow))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var instanceId = await WexflowServer.WexflowEngine.StartWorkflowAsync(user.Username, workflowId);

                var resStr = JsonConvert.SerializeObject(instanceId.ToString());
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Starts a workflow with variables.
        /// </summary>
        private void StartWorkflowWithVariables()
        {
            Post(GetPattern("start-with-variables"), async args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var json = RequestStream.FromStream(Request.Body).AsString();

                var o = JObject.Parse(json);
                var workflowId = o.Value<int>("WorkflowId");
                var variables = o.Value<JArray>("Variables");

                var restVariables = new List<Core.Variable>();
                if (variables != null)
                {
                    foreach (var variable in variables)
                    {
                        restVariables.Add(new Core.Variable { Key = variable.Value<string>("Name"), Value = variable.Value<string>("Value") });
                    }
                }

                var workflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                if (workflow == null || !IsAuthorizedForWorkflow(user, workflow))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var instanceId = await WexflowServer.WexflowEngine.StartWorkflowAsync(user.Username, workflowId, restVariables);

                var resStr = JsonConvert.SerializeObject(instanceId.ToString());
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Stops a workflow.
        /// </summary>
        private void StopWorkflow()
        {
            Post(GetPattern("stop"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int workflowId = int.Parse(Request.Query["w"].ToString());
                Guid instanceId = Guid.Parse(Request.Query["i"].ToString());

                var workflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                if (workflow == null || !IsAuthorizedForWorkflow(user, workflow))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var res = WexflowServer.WexflowEngine.StopWorkflow(workflowId, instanceId, user.Username);

                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Suspends a workflow.
        /// </summary>
        private void SuspendWorkflow()
        {
            Post(GetPattern("suspend"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int workflowId = int.Parse(Request.Query["w"].ToString());
                Guid instanceId = Guid.Parse(Request.Query["i"].ToString());

                var workflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                if (workflow == null || !IsAuthorizedForWorkflow(user, workflow))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var res = WexflowServer.WexflowEngine.SuspendWorkflow(workflowId, instanceId);

                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Resumes a workflow.
        /// </summary>
        private void ResumeWorkflow()
        {
            Post(GetPattern("resume"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int workflowId = int.Parse(Request.Query["w"].ToString());
                Guid instanceId = Guid.Parse(Request.Query["i"].ToString());

                var workflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                if (workflow == null || !IsAuthorizedForWorkflow(user, workflow))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                WexflowServer.WexflowEngine.ResumeWorkflow(workflowId, instanceId);

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Approves a workflow.
        /// </summary>
        private void ApproveWorkflow()
        {
            Post(GetPattern("approve"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int workflowId = int.Parse(Request.Query["w"].ToString());
                Guid instanceId = Guid.Parse(Request.Query["i"].ToString());

                var workflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                if (workflow == null || !IsAuthorizedForWorkflow(user, workflow))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var res = WexflowServer.WexflowEngine.ApproveWorkflow(workflowId, instanceId, user.Username);

                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Rejects a workflow.
        /// </summary>
        private void RejectWorkflow()
        {
            Post(GetPattern("reject"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                int workflowId = int.Parse(Request.Query["w"].ToString());
                Guid instanceId = Guid.Parse(Request.Query["i"].ToString());

                var workflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                if (workflow == null || !IsAuthorizedForWorkflow(user, workflow))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var res = WexflowServer.WexflowEngine.RejectWorkflow(workflowId, instanceId, user.Username);

                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns workflow's tasks.
        /// </summary>
        private void GetTasks()
        {
            Get(GetPattern("tasks/{id}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var wf = WexflowServer.WexflowEngine.GetWorkflow((int)args.id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    IList<TaskInfo> taskInfos = new List<TaskInfo>();

                    foreach (var task in wf.Tasks)
                    {
                        IList<SettingInfo> settingInfos = new List<SettingInfo>();

                        foreach (var setting in task.Settings)
                        {
                            IList<AttributeInfo> attributeInfos = new List<AttributeInfo>();

                            foreach (var attribute in setting.Attributes)
                            {
                                var attributeInfo = new AttributeInfo(attribute.Name, attribute.Value);
                                attributeInfos.Add(attributeInfo);
                            }

                            var settingInfo = new SettingInfo(setting.Name, setting.Value, attributeInfos.ToArray());
                            settingInfos.Add(settingInfo);
                        }

                        var taskInfo = new TaskInfo(task.Id, task.Name, task.Description, task.IsEnabled, settingInfos.ToArray());

                        taskInfos.Add(taskInfo);
                    }

                    var tasksStr = JsonConvert.SerializeObject(taskInfos);
                    var tasksBytes = Encoding.UTF8.GetBytes(tasksStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(tasksBytes, 0, tasksBytes.Length)
                    };
                }

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Returns next vacant Task Id.
        /// </summary>
        private void GetNewWorkflowId()
        {
            Get(GetPattern("workflow-id"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var workflowId = 0;

                try
                {
                    var workflows = WexflowServer.WexflowEngine.Workflows;

                    if (workflows != null && workflows.Count > 0)
                    {
                        workflowId = workflows.Select(w => w.Id).Max() + 1;
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                }

                var workflowIdStr = JsonConvert.SerializeObject(workflowId);
                var workflowIdBytes = Encoding.UTF8.GetBytes(workflowIdStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(workflowIdBytes, 0, workflowIdBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns a workflow as XML.
        /// </summary>
        private void GetWorkflowXml()
        {
            Get(GetPattern("xml/{id}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow((int)args.id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var xmlStr = JsonConvert.SerializeObject(wf.Xml);
                    var xmlBytes = Encoding.UTF8.GetBytes(xmlStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(xmlBytes, 0, xmlBytes.Length)
                    };
                }

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Returns a workflow as JSON.
        /// </summary>
        private void GetWorkflowJson()
        {
            Get(GetPattern("json/{id}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow((int)args.id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var variables = new List<Contracts.Variable>();
                    foreach (var variable in wf.LocalVariables)
                    {
                        variables.Add(new Contracts.Variable { Key = variable.Key, Value = variable.Value });
                    }

                    var wi = new Contracts.Workflow.WorkflowInfo
                    {
                        Id = wf.Id,
                        Name = wf.Name,
                        FilePath = wf.FilePath,
                        LaunchType = (int)wf.LaunchType,
                        Period = wf.Period.ToString(),
                        CronExpression = wf.CronExpression,
                        IsEnabled = wf.IsEnabled,
                        IsApproval = wf.IsApproval,
                        EnableParallelJobs = wf.EnableParallelJobs,
                        Description = wf.Description,
                        LocalVariables = variables.ToArray(),
                        RetryCount = wf.RetryCount,
                        RetryTimeout = wf.RetryTimeout
                    };

                    var tasks = new List<TaskInfo>();
                    foreach (var task in wf.Tasks)
                    {
                        var settings = new List<SettingInfo>();
                        foreach (var setting in task.Settings)
                        {
                            var attributes = new List<AttributeInfo>();
                            foreach (var attr in setting.Attributes)
                            {
                                attributes.Add(new AttributeInfo(attr.Name, attr.Value));
                            }

                            settings.Add(new SettingInfo(setting.Name, setting.Value, attributes.ToArray()));
                        }
                        tasks.Add(new TaskInfo(task.Id, task.Name, task.Description, task.IsEnabled, settings.ToArray()));
                    }

                    var workflow = new Contracts.Workflow.Workflow
                    {
                        WorkflowInfo = wi,
                        Tasks = tasks.ToArray(),
                        ExecutionGraph = wf.ExecutionGraph
                    };

                    var jsonStr = JsonConvert.SerializeObject(workflow);
                    var jsonbBytes = Encoding.UTF8.GetBytes(jsonStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(jsonbBytes, 0, jsonbBytes.Length)
                    };
                }

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Returns task names.
        /// </summary>
        private void GetTaskNames()
        {
            Get(GetPattern("task-names"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                TaskName[] taskNames;
                try
                {
                    var array = JArray.Parse(File.ReadAllText(WexflowServer.WexflowEngine.TasksNamesFile));
                    taskNames = array.ToObject<TaskName[]>().OrderBy(x => x.Name).ToArray();
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                    taskNames = new[] { new TaskName { Name = "TasksNames.json is not valid." } };
                }

                var taskNamesStr = JsonConvert.SerializeObject(taskNames);
                var taskNamesBytes = Encoding.UTF8.GetBytes(taskNamesStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(taskNamesBytes, 0, taskNamesBytes.Length)
                };
            });
        }

        /// <summary>
        /// Searches for task names.
        /// </summary>
        private void SearchTaskNames()
        {
            Get(GetPattern("search-task-names"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keywordToUpper = Request.Query["s"].ToString().ToUpper();

                TaskName[] taskNames;
                try
                {
                    var array = JArray.Parse(File.ReadAllText(WexflowServer.WexflowEngine.TasksNamesFile));
                    taskNames = array
                    .ToObject<TaskName[]>()
                    .Where(x => x.Name.ToUpper().Contains(keywordToUpper))
                    .OrderBy(x => x.Name).ToArray();
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                    taskNames = new[] { new TaskName { Name = "TasksNames.json is not valid." } };
                }

                var taskNamesStr = JsonConvert.SerializeObject(taskNames);
                var taskNamesBytes = Encoding.UTF8.GetBytes(taskNamesStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(taskNamesBytes, 0, taskNamesBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns task settings.
        /// </summary>
        private void GetSettings()
        {
            Get(GetPattern("settings/{taskName}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                TaskSetting[] taskSettings;
                try
                {
                    var o = JObject.Parse(File.ReadAllText(WexflowServer.WexflowEngine.TasksSettingsFile));
                    dynamic token = o.SelectToken(args.taskName);
                    taskSettings = token != null ? token.ToObject<TaskSetting[]>() : Array.Empty<TaskSetting>();
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                    taskSettings = new[] { new TaskSetting { Name = "TasksSettings.json is not valid." } };
                }

                var taskSettingsStr = JsonConvert.SerializeObject(taskSettings);
                var taskSettingsBytes = Encoding.UTF8.GetBytes(taskSettingsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(taskSettingsBytes, 0, taskSettingsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns a task as XML.
        /// </summary>
        private void GetTaskXml()
        {
            Post(GetPattern("task-to-xml"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var task = JObject.Parse(json);

                    var taskId = (int)task.SelectToken("Id");
                    var taskName = (string)task.SelectToken("Name") ?? throw new InvalidOperationException();
                    var taskDesc = (string)task.SelectToken("Description") ?? throw new InvalidOperationException();
                    var isTaskEnabled = (bool)task.SelectToken("IsEnabled");

                    var xtask = new XElement("Task"
                        , new XAttribute("id", taskId)
                        , new XAttribute("name", taskName)
                        , new XAttribute("description", taskDesc)
                        , new XAttribute("enabled", isTaskEnabled.ToString().ToLower())
                    );

                    var settings = task.SelectToken("Settings") ?? throw new InvalidOperationException();
                    foreach (var setting in settings)
                    {
                        var settingName = (string)setting.SelectToken("Name") ?? throw new InvalidOperationException();
                        var settingValue = (string)setting.SelectToken("Value");

                        var xsetting = new XElement("Setting"
                            , new XAttribute("name", settingName)
                        );

                        if (settingName == "selectFiles" || settingName == "selectAttachments")
                        {
                            if (!string.IsNullOrEmpty(settingValue))
                            {
                                xsetting.SetAttributeValue("value", settingValue);
                            }
                        }
                        else
                        {
                            xsetting.SetAttributeValue("value", settingValue);
                        }

                        var attributes = setting.SelectToken("Attributes") ?? throw new InvalidOperationException();
                        foreach (var attribute in attributes)
                        {
                            var attributeName = (string)attribute.SelectToken("Name");
                            var attributeValue = (string)attribute.SelectToken("Value");
                            xsetting.SetAttributeValue(attributeName ?? throw new InvalidOperationException(), attributeValue);
                        }

                        xtask.Add(xsetting);
                    }

                    var xtaskXml = xtask.ToString();
                    var xtaskXmlStr = JsonConvert.SerializeObject(xtaskXml);
                    var xtaskXmlBytes = Encoding.UTF8.GetBytes(xtaskXmlStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(xtaskXmlBytes, 0, xtaskXmlBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);
                    return new Response
                    {
                        ContentType = "application/json"
                    };
                }
            });
        }

        /// <summary>
        /// Checks if a workflow id is valid.
        /// </summary>
        private void IsWorkflowIdValid()
        {
            Get(GetPattern("is-workflow-id-valid/{id}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                dynamic workflowId = args.id;
                foreach (var workflow in WexflowServer.WexflowEngine.Workflows)
                {
                    if (workflow.Id == workflowId)
                    {
                        var falseStr = JsonConvert.SerializeObject(false);
                        var falseBytes = Encoding.UTF8.GetBytes(falseStr);

                        return new Response
                        {
                            ContentType = "application/json",
                            Contents = s => s.Write(falseBytes, 0, falseBytes.Length)
                        };
                    }
                }

                var trueStr = JsonConvert.SerializeObject(true);
                var trueBytes = Encoding.UTF8.GetBytes(trueStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(trueBytes, 0, trueBytes.Length)
                };
            });
        }

        /// <summary>
        /// Checks if a cron expression is valid.
        /// </summary>
        private void IsCronExpressionValid()
        {
            Get(GetPattern("is-cron-expression-valid"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string expression = Request.Query["e"].ToString();
                var res = WexflowEngine.IsCronExpressionValid(expression);
                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Checks if a period is valid.
        /// </summary>
        private void IsPeriodValid()
        {
            Get(GetPattern("is-period-valid/{period}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                bool res = TimeSpan.TryParse(args.period?.ToString(), out TimeSpan _);
                string resStr = JsonConvert.SerializeObject(res);
                byte[] resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Checks if the XML of a workflow is valid.
        /// </summary>
        private void IsXmlWorkflowValid()
        {
            Post(GetPattern("is-xml-workflow-valid"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);
                    var xml = o.Value<string>("xml");
                    var xdoc = XDocument.Parse(xml);

                    _ = new Core.Workflow(
                             WexflowServer.WexflowEngine
                          , 1
                          , new ConcurrentDictionary<Guid, Core.Workflow>()
                          , "-1"
                          , xdoc.ToString()
                          , WexflowServer.WexflowEngine.TempFolder
                          , WexflowServer.WexflowEngine.TasksFolder
                          , WexflowServer.WexflowEngine.ApprovalFolder
                          , WexflowServer.WexflowEngine.XsdPath
                          , WexflowServer.WexflowEngine.Database
                          , WexflowServer.WexflowEngine.GlobalVariablesFile
                        );

                    var resStr = JsonConvert.SerializeObject(true);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Saves a workflow from XML.
        /// </summary>
        private void SaveXmlWorkflow()
        {
            Post(GetPattern("save-xml"), async args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var res = false;

                    var o = JObject.Parse(json);
                    var workflowId = int.Parse((string)o.SelectToken("workflowId") ?? throw new InvalidOperationException());
                    var path = (string)o.SelectToken("filePath");
                    var xml = (string)o.SelectToken("xml") ?? throw new InvalidOperationException();

                    var idFromXml = WexflowServer.WexflowEngine.GetWorkflowId(xml);

                    if (idFromXml == -1)
                    {
                        var ressrWrongWorkflowId = new SaveResult { FilePath = path, Result = false, WrongWorkflowId = false, WrongXml = true };
                        var resStrWrongWorkflowId = JsonConvert.SerializeObject(ressrWrongWorkflowId);
                        var resBytesWrongWorkflowId = Encoding.UTF8.GetBytes(resStrWrongWorkflowId);

                        return new Response
                        {
                            ContentType = "application/json",
                            Contents = s => s.Write(resBytesWrongWorkflowId, 0, resBytesWrongWorkflowId.Length)
                        };
                    }

                    if (idFromXml != workflowId)
                    {
                        var ressrWrongWorkflowId = new SaveResult { FilePath = path, Result = false, WrongWorkflowId = true };
                        var resStrWrongWorkflowId = JsonConvert.SerializeObject(ressrWrongWorkflowId);
                        var resBytesWrongWorkflowId = Encoding.UTF8.GetBytes(resStrWrongWorkflowId);

                        return new Response
                        {
                            ContentType = "application/json",
                            Contents = s => s.Write(resBytesWrongWorkflowId, 0, resBytesWrongWorkflowId.Length)
                        };
                    }

                    if (user.UserProfile == Core.Db.UserProfile.SuperAdministrator)
                    {
                        var id = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, xml, true);
                        res = id != "-1";
                    }
                    else if (user.UserProfile == Core.Db.UserProfile.Administrator)
                    {
                        var workflow = WexflowServer.WexflowEngine.Workflows.FirstOrDefault(w => w.Id == workflowId);

                        if (workflow != null)
                        {
                            var check = WexflowServer.WexflowEngine.CheckUserWorkflow(user.GetDbId(), workflow.DbId);
                            if (check)
                            {
                                var id = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, xml, true);
                                res = id != "-1";
                            }
                        }
                        else
                        {
                            var id = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, xml, true);
                            res = id != "-1";
                        }
                    }

                    if (WexflowServer.WexflowEngine.EnableWorkflowsHotFolder)
                    {
                        if (res)
                        {
                            var workflowsFolder = WexflowServer.WexflowEngine.WorkflowsFolder;
                            if (string.IsNullOrEmpty(path) || !IsPathUnderDirectory(path, workflowsFolder))
                            {
                                path = Path.Combine(workflowsFolder, $"Workflow_{workflowId}.xml");
                                WexflowServer.WexflowEngine.GetWorkflow(workflowId).FilePath = path;
                            }
                            var xdoc = XDocument.Parse(xml);
                            xdoc.Save(Path.GetFullPath(path));
                        }
                    }
                    else
                    {
                        path = null;
                    }

                    var ressr = new SaveResult { FilePath = path, Result = res };
                    var resStr = JsonConvert.SerializeObject(ressr);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(new SaveResult { FilePath = string.Empty, Result = false });
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        private string DecodeBase64(string str)
        {
            var data = Convert.FromBase64String(str);
            var decodedString = Encoding.UTF8.GetString(data);
            return decodedString;
        }

        private Response GetFalseResponse()
        {
            var qFalseStr = JsonConvert.SerializeObject(false);
            var qFalseBytes = Encoding.UTF8.GetBytes(qFalseStr);

            return new Response
            {
                ContentType = "application/json",
                Contents = s => s.Write(qFalseBytes, 0, qFalseBytes.Length)
            };
        }

        private static XElement JsonNodeToXmlNode(JToken node)
        {
            var ifId = (int?)node.SelectToken("IfId");
            var whileId = (int?)node.SelectToken("WhileId");
            var switchId = (int?)node.SelectToken("SwitchId");
            if (ifId != null)
            {
                var xif = new XElement(Xn + "If", new XAttribute("id", (int)node.SelectToken("Id")),
                    new XAttribute("parent", (int)node.SelectToken("ParentId")),
                    new XAttribute("if", ifId));

                var xdo = new XElement(Xn + "Do");
                var doNodes = (JArray)node.SelectToken("DoNodes");
                if (doNodes != null)
                {
                    foreach (var doNode in doNodes)
                    {
                        xdo.Add(JsonNodeToXmlNode(doNode));
                    }
                }
                xif.Add(xdo);

                var xelse = new XElement(Xn + "Else");
                var elseNodesToken = node.SelectToken("ElseNodes");
                if (elseNodesToken != null && elseNodesToken.HasValues)
                {
                    var elseNodes = (JArray)elseNodesToken;
                    foreach (var elseNode in elseNodes)
                    {
                        xelse.Add(JsonNodeToXmlNode(elseNode));
                    }

                    if (elseNodes.Count > 0)
                    {
                        xif.Add(xelse);
                    }
                }

                return xif;
            }
            else if (whileId != null)
            {
                var xwhile = new XElement(Xn + "While", new XAttribute("id", (int)node.SelectToken("Id")),
                    new XAttribute("parent", (int)node.SelectToken("ParentId")),
                    new XAttribute("while", whileId));

                var doNodes = (JArray)node.SelectToken("Nodes");
                if (doNodes != null)
                {
                    foreach (var doNode in doNodes)
                    {
                        xwhile.Add(JsonNodeToXmlNode(doNode));
                    }
                }

                return xwhile;
            }
            else if (switchId != null)
            {
                var xswitch = new XElement(Xn + "Switch", new XAttribute("id", (int)node.SelectToken("Id")),
                    new XAttribute("parent", (int)node.SelectToken("ParentId")),
                    new XAttribute("switch", switchId));

                var cases = (JArray)node.SelectToken("Cases") ?? throw new InvalidOperationException();
                foreach (var @case in cases)
                {
                    var value = (string)@case.SelectToken("Value") ?? throw new InvalidOperationException();

                    var xcase = new XElement(Xn + "Case", new XAttribute("value", value));

                    var doNodes = (JArray)@case.SelectToken("Nodes");
                    if (doNodes != null)
                    {
                        foreach (var doNode in doNodes)
                        {
                            xcase.Add(JsonNodeToXmlNode(doNode));
                        }
                    }

                    xswitch.Add(xcase);
                }

                var @default = (JArray)node.SelectToken("Default");
                if (@default != null && @default.Count > 0)
                {
                    var xdefault = new XElement(Xn + "Default");

                    foreach (var doNode in @default)
                    {
                        xdefault.Add(JsonNodeToXmlNode(doNode));
                    }

                    xswitch.Add(xdefault);
                }

                return xswitch;
            }
            else
            {
                var taskId = (int)node.SelectToken("Id");
                var parentId = (int)node.SelectToken("ParentId");
                var xtask = new XElement(Xn + "Task", new XAttribute("id", taskId),
                    new XElement(Xn + "Parent", new XAttribute("id", parentId)));
                return xtask;
            }
        }

        private XElement GetExecutionGraph(JToken eg)
        {
            if (eg != null && eg.Any())
            {
                var xeg = new XElement(Xn + "ExecutionGraph");
                var nodes = (JArray)eg.SelectToken("Nodes");
                if (nodes != null)
                {
                    foreach (var node in nodes)
                    {
                        xeg.Add(JsonNodeToXmlNode(node));
                    }
                }

                var onSuccess = eg.SelectToken("OnSuccess");
                if (onSuccess != null && onSuccess.Any())
                {
                    var xEvent = new XElement(Xn + "OnSuccess");
                    var doNodes = (JArray)onSuccess.SelectToken("Nodes") ?? throw new InvalidOperationException();
                    foreach (var doNode in doNodes)
                    {
                        xEvent.Add(JsonNodeToXmlNode(doNode));
                    }
                    xeg.Add(xEvent);
                }

                var onWarning = eg.SelectToken("OnWarning");
                if (onWarning != null && onWarning.Any())
                {
                    var xEvent = new XElement(Xn + "OnWarning");
                    var doNodes = (JArray)onWarning.SelectToken("Nodes") ?? throw new InvalidOperationException();
                    foreach (var doNode in doNodes)
                    {
                        xEvent.Add(JsonNodeToXmlNode(doNode));
                    }
                    xeg.Add(xEvent);
                }

                var onError = eg.SelectToken("OnError");
                if (onError != null && onError.Any())
                {
                    var xEvent = new XElement(Xn + "OnError");
                    var doNodes = (JArray)onError.SelectToken("Nodes") ?? throw new InvalidOperationException();
                    foreach (var doNode in doNodes)
                    {
                        xEvent.Add(JsonNodeToXmlNode(doNode));
                    }
                    xeg.Add(xEvent);
                }

                var onRejected = eg.SelectToken("OnRejected");
                if (onRejected != null && onRejected.Any())
                {
                    var xEvent = new XElement(Xn + "OnRejected");
                    var doNodes = (JArray)onRejected.SelectToken("Nodes") ?? throw new InvalidOperationException();
                    foreach (var doNode in doNodes)
                    {
                        xEvent.Add(JsonNodeToXmlNode(doNode));
                    }
                    xeg.Add(xEvent);
                }

                return xeg;
            }

            return null;
        }

        private async System.Threading.Tasks.Task<SaveResult> SaveJsonWorkflow(Core.Db.User user, string json)
        {
            var o = JObject.Parse(json);
            var wi = o.SelectToken("WorkflowInfo") ?? throw new InvalidOperationException();
            var currentWorkflowId = (int)wi.SelectToken("Id");
            var isNew = WexflowServer.WexflowEngine.Workflows.All(w => w.Id != currentWorkflowId);
            var path = string.Empty;

            if (isNew)
            {
                var xdoc = new XDocument();

                var workflowId = (int)wi.SelectToken("Id");
                var workflowName = (string)wi.SelectToken("Name");
                var workflowLaunchType = (LaunchType)(int)wi.SelectToken("LaunchType");
                var p = (string)wi.SelectToken("Period");
                var workflowPeriod = TimeSpan.Parse(string.IsNullOrEmpty(p) ? "00.00:00:00" : p);
                var cronExpression = (string)wi.SelectToken("CronExpression");

                if (workflowLaunchType == LaunchType.Cron && !WexflowEngine.IsCronExpressionValid(cronExpression))
                {
                    throw new Exception($"The cron expression '{cronExpression}' is not valid.");
                }

                var isWorkflowEnabled = (bool)wi.SelectToken("IsEnabled");
                var isWorkflowApproval = (bool)wi.SelectToken("IsApproval");
                var enableParallelJobs = (bool)wi.SelectToken("EnableParallelJobs");
                var workflowDesc = (string)wi.SelectToken("Description");

                var retryCount = (int)wi.SelectToken("RetryCount");
                var retryTimeout = (int)wi.SelectToken("RetryTimeout");

                var xLocalVariables = new XElement(Xn + "LocalVariables");
                var variables = wi.SelectToken("LocalVariables");
                if (variables != null)
                {
                    foreach (var variable in variables)
                    {
                        var key = (string)variable.SelectToken("Key");
                        var value = (string)variable.SelectToken("Value");

                        var xVariable = new XElement(Xn + "Variable"
                            , new XAttribute("name", key)
                            , new XAttribute("value", value)
                        );

                        xLocalVariables.Add(xVariable);
                    }
                }

                var xtasks = new XElement(Xn + "Tasks");
                var tasks = o.SelectToken("Tasks");
                foreach (var task in tasks)
                {
                    var taskId = (int)task.SelectToken("Id");
                    var taskName = (string)task.SelectToken("Name");
                    var taskDesc = (string)task.SelectToken("Description");
                    var isTaskEnabled = (bool)task.SelectToken("IsEnabled");

                    var xtask = new XElement(Xn + "Task"
                        , new XAttribute("id", taskId)
                        , new XAttribute("name", taskName)
                        , new XAttribute("description", taskDesc)
                        , new XAttribute("enabled", isTaskEnabled.ToString().ToLower())
                    );

                    var settings = task.SelectToken("Settings");
                    foreach (var setting in settings)
                    {
                        var settingName = (string)setting.SelectToken("Name");
                        var settingValue = (string)setting.SelectToken("Value");

                        var xsetting = new XElement(Xn + "Setting"
                            , new XAttribute("name", settingName)
                        );

                        if (settingName == "selectFiles" || settingName == "selectAttachments")
                        {
                            if (!string.IsNullOrEmpty(settingValue))
                            {
                                xsetting.SetAttributeValue("value", settingValue);
                            }
                        }
                        else
                        {
                            xsetting.SetAttributeValue("value", settingValue);
                        }

                        var attributes = setting.SelectToken("Attributes");
                        foreach (var attribute in attributes)
                        {
                            var attributeName = (string)attribute.SelectToken("Name");
                            var attributeValue = (string)attribute.SelectToken("Value");
                            xsetting.SetAttributeValue(attributeName, attributeValue);
                        }

                        if (settingName == "selectFiles" || settingName == "selectAttachments" || (settingName != "selectFiles" && settingName != "selectAttachments" && !string.IsNullOrEmpty(settingValue)))
                        {
                            xtask.Add(xsetting);
                        }
                    }

                    xtasks.Add(xtask);
                }

                var xwf = new XElement(Xn + "Workflow"
                    , new XAttribute("id", workflowId)
                    , new XAttribute("name", workflowName)
                    , new XAttribute("description", workflowDesc)
                    , new XElement(Xn + "Settings"
                        , new XElement(Xn + "Setting"
                            , new XAttribute("name", "launchType")
                            , new XAttribute("value", workflowLaunchType.ToString().ToLower()))
                        , new XElement(Xn + "Setting"
                            , new XAttribute("name", "enabled")
                            , new XAttribute("value", isWorkflowEnabled.ToString().ToLower()))
                        , new XElement(Xn + "Setting"
                        , new XAttribute("name", "approval")
                        , new XAttribute("value", isWorkflowApproval.ToString().ToLower()))
                        , new XElement(Xn + "Setting"
                        , new XAttribute("name", "enableParallelJobs")
                        , new XAttribute("value", enableParallelJobs.ToString().ToLower()))
                        , new XElement(Xn + "Setting"
                            , new XAttribute("name", "retryCount")
                            , new XAttribute("value", retryCount))
                        , new XElement(Xn + "Setting"
                            , new XAttribute("name", "retryTimeout")
                            , new XAttribute("value", retryTimeout))
                    )
                    , xLocalVariables
                    , xtasks
                );

                if (workflowLaunchType == LaunchType.Periodic)
                {
                    xwf.Element(Xn + "Settings").Add(
                         new XElement(Xn + "Setting"
                            , new XAttribute("name", "period")
                            , new XAttribute("value", workflowPeriod.ToString(@"dd\.hh\:mm\:ss")))
                        );
                }

                if (workflowLaunchType == LaunchType.Cron)
                {
                    xwf.Element(Xn + "Settings").Add(
                         new XElement(Xn + "Setting"
                            , new XAttribute("name", "cronExpression")
                            , new XAttribute("value", cronExpression))
                        );
                }

                var eg = o.SelectToken("ExecutionGraph");
                var xeg = GetExecutionGraph(eg);
                if (xeg != null)
                {
                    xwf.Add(xeg);
                }

                xdoc.Add(xwf);
                var id = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, xdoc.ToString(), true);

                if (id == "-1")
                {
                    return new SaveResult { FilePath = path, Result = false };
                }

                if (WexflowServer.WexflowEngine.EnableWorkflowsHotFolder)
                {
                    var workflowsFolder = WexflowServer.WexflowEngine.WorkflowsFolder;
                    path = (string)wi.SelectToken("FilePath");
                    if (string.IsNullOrEmpty(path) || !IsPathUnderDirectory(path, workflowsFolder))
                    {
                        path = Path.Combine(workflowsFolder, $"Workflow_{workflowId}.xml");
                        WexflowServer.WexflowEngine.GetWorkflow(workflowId).FilePath = path;
                    }
                    xdoc.Save(Path.GetFullPath(path));
                }
                else
                {
                    path = null;
                }
            }
            else
            {
                var wf = WexflowServer.WexflowEngine.GetWorkflow(currentWorkflowId);
                if (wf != null)
                {
                    var xdoc = wf.XDoc;

                    var workflowId = (int)wi.SelectToken("Id");
                    var workflowName = (string)wi.SelectToken("Name") ?? throw new InvalidOperationException();
                    var workflowLaunchType = (LaunchType)(int)wi.SelectToken("LaunchType");
                    var p = (string)wi.SelectToken("Period");
                    var workflowPeriod = TimeSpan.Parse(string.IsNullOrEmpty(p) ? "00.00:00:00" : p);
                    var cronExpression = (string)wi.SelectToken("CronExpression");

                    if (workflowLaunchType == LaunchType.Cron &&
                        !WexflowEngine.IsCronExpressionValid(cronExpression))
                    {
                        throw new Exception($"The cron expression '{cronExpression}' is not valid.");
                    }

                    var isWorkflowEnabled = (bool)wi.SelectToken("IsEnabled");
                    var isWorkflowApproval = (bool)(wi.SelectToken("IsApproval") ?? false);
                    var enableParallelJobs = (bool)(wi.SelectToken("EnableParallelJobs") ?? true);
                    var workflowDesc = (string)wi.SelectToken("Description") ?? string.Empty;

                    var retryCount = (int)wi.SelectToken("RetryCount");
                    var retryTimeout = (int)wi.SelectToken("RetryTimeout");

                    if (xdoc.Root == null)
                    {
                        throw new InvalidOperationException("Root is null");
                    }

                    (xdoc.Root.Attribute("id") ?? throw new InvalidOperationException()).Value = workflowId.ToString();
                    (xdoc.Root.Attribute("name") ?? throw new InvalidOperationException()).Value = workflowName;
                    (xdoc.Root.Attribute("description") ?? throw new InvalidOperationException()).Value = workflowDesc;

                    var xwfEnabled = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='enabled']",
                        wf.XmlNamespaceManager) ?? throw new InvalidOperationException();
                    (xwfEnabled.Attribute("value") ?? throw new InvalidOperationException()).Value = isWorkflowEnabled.ToString().ToLower();
                    var xwfLaunchType = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='launchType']",
                        wf.XmlNamespaceManager) ?? throw new InvalidOperationException();
                    (xwfLaunchType.Attribute("value") ?? throw new InvalidOperationException()).Value = workflowLaunchType.ToString().ToLower();

                    var xwfApproval = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='approval']",
                    wf.XmlNamespaceManager);
                    if (xwfApproval == null)
                    {
                        (xdoc.Root.XPathSelectElement("wf:Settings", wf.XmlNamespaceManager) ?? throw new InvalidOperationException())
                            .Add(new XElement(Xn + "Setting"
                                    , new XAttribute("name", "approval")
                                    , new XAttribute("value", isWorkflowApproval.ToString().ToLower())));
                    }
                    else
                    {
                        (xwfApproval.Attribute("value") ?? throw new InvalidOperationException()).Value = isWorkflowApproval.ToString().ToLower();
                    }

                    var xwfEnableParallelJobs = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='enableParallelJobs']",
                    wf.XmlNamespaceManager);
                    if (xwfEnableParallelJobs == null)
                    {
                        (xdoc.Root.XPathSelectElement("wf:Settings", wf.XmlNamespaceManager) ?? throw new InvalidOperationException())
                            .Add(new XElement(Xn + "Setting"
                                    , new XAttribute("name", "enableParallelJobs")
                                    , new XAttribute("value", enableParallelJobs.ToString().ToLower())));
                    }
                    else
                    {
                        (xwfEnableParallelJobs.Attribute("value") ?? throw new InvalidOperationException()).Value = enableParallelJobs.ToString().ToLower();
                    }

                    var xwfPeriod = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='period']",
                        wf.XmlNamespaceManager);
                    if (workflowLaunchType == LaunchType.Periodic)
                    {
                        if (xwfPeriod != null)
                        {
                            (xwfPeriod.Attribute("value") ?? throw new InvalidOperationException()).Value = workflowPeriod.ToString(@"dd\.hh\:mm\:ss");
                        }
                        else
                        {
                            (xdoc.Root.XPathSelectElement("wf:Settings", wf.XmlNamespaceManager) ?? throw new InvalidOperationException())
                                .Add(new XElement(wf.XNamespaceWf + "Setting", new XAttribute("name", "period"),
                                    new XAttribute("value", workflowPeriod.ToString())));
                        }
                    }

                    var xwfCronExpression = xdoc.Root.XPathSelectElement(
                        "wf:Settings/wf:Setting[@name='cronExpression']",
                        wf.XmlNamespaceManager);

                    if (workflowLaunchType == LaunchType.Cron)
                    {
                        if (xwfCronExpression != null)
                        {
                            (xwfCronExpression.Attribute("value") ?? throw new InvalidOperationException()).Value = cronExpression ?? string.Empty;
                        }
                        else if (!string.IsNullOrEmpty(cronExpression))
                        {
                            xdoc.Root.XPathSelectElement("wf:Settings", wf.XmlNamespaceManager)
                                .Add(new XElement(wf.XNamespaceWf + "Setting", new XAttribute("name", "cronExpression"),
                                    new XAttribute("value", cronExpression)));
                        }
                    }
                    else
                    {
                        if (xwfCronExpression != null)
                        {
                            xwfCronExpression.Attribute("value").Value = cronExpression ?? string.Empty;
                        }
                    }

                    var xwfRetryCount = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='retryCount']",
                        wf.XmlNamespaceManager);
                    if (xwfRetryCount != null)
                    {
                        (xwfRetryCount.Attribute("value") ?? throw new InvalidOperationException()).Value = retryCount.ToString();
                    }
                    else
                    {
                        (xdoc.Root.XPathSelectElement("wf:Settings", wf.XmlNamespaceManager) ?? throw new InvalidOperationException())
                            .Add(new XElement(wf.XNamespaceWf + "Setting", new XAttribute("name", "retryCount"),
                                new XAttribute("value", retryCount)));
                    }

                    var xwfRetryTimeout = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='retryTimeout']",
                        wf.XmlNamespaceManager);
                    if (xwfRetryTimeout != null)
                    {
                        (xwfRetryTimeout.Attribute("value") ?? throw new InvalidOperationException()).Value = retryTimeout.ToString();
                    }
                    else
                    {
                        (xdoc.Root.XPathSelectElement("wf:Settings", wf.XmlNamespaceManager) ?? throw new InvalidOperationException())
                            .Add(new XElement(wf.XNamespaceWf + "Setting", new XAttribute("name", "retryTimeout"),
                                new XAttribute("value", retryTimeout)));
                    }

                    var xLocalVariables = xdoc.Root.Element(wf.XNamespaceWf + "LocalVariables");
                    if (xLocalVariables != null)
                    {
                        var allVariables = xLocalVariables.Elements(wf.XNamespaceWf + "Variable");
                        allVariables.Remove();
                    }
                    else
                    {
                        xLocalVariables = new XElement(wf.XNamespaceWf + "LocalVariables");
                        xdoc.Root.Element(wf.XNamespaceWf + "Tasks").AddBeforeSelf(xLocalVariables);
                    }

                    var variables = wi.SelectToken("LocalVariables");
                    if (variables != null)
                    {
                        foreach (var variable in variables)
                        {
                            var key = (string)variable.SelectToken("Key");
                            var value = (string)variable.SelectToken("Value");

                            var xVariable = new XElement(wf.XNamespaceWf + "Variable"
                                , new XAttribute("name", key)
                                , new XAttribute("value", value)
                            );

                            xLocalVariables.Add(xVariable);
                        }
                    }

                    var xtasks = xdoc.Root.Element(wf.XNamespaceWf + "Tasks");
                    var alltasks = xtasks.Elements(wf.XNamespaceWf + "Task");
                    alltasks.Remove();

                    var tasks = o.SelectToken("Tasks");
                    foreach (var task in tasks)
                    {
                        var taskId = (int)task.SelectToken("Id");
                        var taskName = (string)task.SelectToken("Name");
                        var taskDesc = (string)task.SelectToken("Description");
                        var isTaskEnabled = (bool)task.SelectToken("IsEnabled");

                        var xtask = new XElement(wf.XNamespaceWf + "Task"
                            , new XAttribute("id", taskId)
                            , new XAttribute("name", taskName)
                            , new XAttribute("description", taskDesc)
                            , new XAttribute("enabled", isTaskEnabled.ToString().ToLower())
                        );

                        var settings = task.SelectToken("Settings");
                        foreach (var setting in settings)
                        {
                            var settingName = (string)setting.SelectToken("Name");
                            var settingValue = (string)setting.SelectToken("Value");

                            var xsetting = new XElement(wf.XNamespaceWf + "Setting"
                                , new XAttribute("name", settingName)
                            );

                            if (settingName == "selectFiles" || settingName == "selectAttachments")
                            {
                                if (!string.IsNullOrEmpty(settingValue))
                                {
                                    xsetting.SetAttributeValue("value", settingValue);
                                }
                            }
                            else
                            {
                                xsetting.SetAttributeValue("value", settingValue);
                            }

                            var attributes = setting.SelectToken("Attributes");
                            foreach (var attribute in attributes)
                            {
                                var attributeName = (string)attribute.SelectToken("Name");
                                var attributeValue = (string)attribute.SelectToken("Value");
                                xsetting.SetAttributeValue(attributeName, attributeValue);
                            }

                            if (settingName == "selectFiles" || settingName == "selectAttachments" || (settingName != "selectFiles" && settingName != "selectAttachments" && !string.IsNullOrEmpty(settingValue)))
                            {
                                xtask.Add(xsetting);
                            }
                        }

                        xtasks.Add(xtask);
                    }

                    var xExecutionGraph = xdoc.Root.XPathSelectElement(
                        "wf:ExecutionGraph",
                        wf.XmlNamespaceManager);

                    xExecutionGraph?.Remove();

                    var eg = o.SelectToken("ExecutionGraph");
                    var xeg = GetExecutionGraph(eg);
                    if (xeg != null)
                    {
                        xdoc.Root.Add(xeg);
                    }

                    var qid = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, xdoc.ToString(), true);
                    if (qid == "-1")
                    {
                        return new SaveResult { FilePath = path, Result = false };
                    }

                    if (WexflowServer.WexflowEngine.EnableWorkflowsHotFolder)
                    {
                        var workflowsFolder = WexflowServer.WexflowEngine.WorkflowsFolder;
                        path = (string)wi.SelectToken("FilePath");
                        if (string.IsNullOrEmpty(path) || !IsPathUnderDirectory(path, workflowsFolder))
                        {
                            path = Path.Combine(workflowsFolder, $"Workflow_{workflowId}.xml");
                            WexflowServer.WexflowEngine.GetWorkflow(workflowId).FilePath = path;
                        }
                        xdoc.Save(Path.GetFullPath(path));
                    }
                    else
                    {
                        path = null;
                    }
                }
            }

            return new SaveResult { FilePath = path, Result = true };
        }

        /// <summary>
        /// Saves a workflow from json.
        /// </summary>
        private void SaveWorkflow()
        {
            Post(GetPattern("save"), async args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);
                    var wi = o.SelectToken("WorkflowInfo") ?? throw new InvalidOperationException();
                    var currentWorkflowId = (int)wi.SelectToken("Id");
                    var isNew = WexflowServer.WexflowEngine.Workflows.All(w => w.Id != currentWorkflowId);

                    if (user.UserProfile == Core.Db.UserProfile.Restricted)
                    {
                        return GetFalseResponse();
                    }

                    if (user.UserProfile == Core.Db.UserProfile.Administrator && !isNew)
                    {
                        var workflowDbId = WexflowServer.WexflowEngine.Workflows.First(w => w.Id == currentWorkflowId).DbId;
                        var check = WexflowServer.WexflowEngine.CheckUserWorkflow(user.GetDbId(), workflowDbId);
                        if (!check)
                        {
                            return GetFalseResponse();
                        }
                    }

                    var res = await SaveJsonWorkflow(user, json);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Disables a workflow.
        /// </summary>
        private void DisableWorkflow()
        {
            Post(GetPattern("disable/{id}"), async args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    int workflowId = args.id;
                    var wf = WexflowServer.WexflowEngine.Workflows.FirstOrDefault(w => w.Id == workflowId);
                    var res = false;

                    if (user.UserProfile == Core.Db.UserProfile.Restricted)
                    {
                        return GetFalseResponse();
                    }

                    if (user.UserProfile == Core.Db.UserProfile.Administrator && wf != null)
                    {
                        var check = WexflowServer.WexflowEngine.CheckUserWorkflow(user.GetDbId(), wf.DbId);
                        if (!check)
                        {
                            return GetFalseResponse();
                        }
                    }

                    if (wf != null)
                    {
                        var xdoc = wf.XDoc;
                        if (xdoc.Root == null)
                        {
                            throw new InvalidOperationException();
                        }

                        var xwfEnabled = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='enabled']",
                        wf.XmlNamespaceManager) ?? throw new InvalidOperationException();
                        (xwfEnabled.Attribute("value") ?? throw new InvalidOperationException()).Value = false.ToString().ToLower();
                        var qid = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, xdoc.ToString(), true);

                        if (qid != "-1")
                        {
                            res = true;
                        }
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Enables a workflow.
        /// </summary>
        private void EnableWorkflow()
        {
            Post(GetPattern("enable/{id}"), async args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    int workflowId = args.id;
                    var wf = WexflowServer.WexflowEngine.Workflows.FirstOrDefault(w => w.Id == workflowId);
                    var res = false;

                    if (user.UserProfile == Core.Db.UserProfile.Restricted)
                    {
                        return GetFalseResponse();
                    }

                    if (user.UserProfile == Core.Db.UserProfile.Administrator && wf != null)
                    {
                        var check = WexflowServer.WexflowEngine.CheckUserWorkflow(user.GetDbId(), wf.DbId);
                        if (!check)
                        {
                            return GetFalseResponse();
                        }
                    }

                    if (wf != null)
                    {
                        var xdoc = wf.XDoc;
                        if (xdoc.Root == null)
                        {
                            throw new InvalidOperationException();
                        }

                        var xwfEnabled = xdoc.Root.XPathSelectElement("wf:Settings/wf:Setting[@name='enabled']",
                        wf.XmlNamespaceManager) ?? throw new InvalidOperationException();
                        (xwfEnabled.Attribute("value") ?? throw new InvalidOperationException()).Value = true.ToString().ToLower();
                        var qid = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, xdoc.ToString(), true);

                        if (qid != "-1")
                        {
                            res = true;
                        }
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Uploads a workflow from a file.
        /// </summary>
        private void UploadWorkflow()
        {
            Post(GetPattern("upload"), async args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var res = false;
                    var ressr = new SaveResult { FilePath = string.Empty, Result = false };

                    var file = Request.Files.Single();
                    var safeFileName = Path.GetFileName(file.Name);
                    if (string.IsNullOrWhiteSpace(safeFileName))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    var ms = new MemoryStream();
                    file.Value.CopyTo(ms);
                    var fileValue = Encoding.UTF8.GetString(ms.ToArray());

                    var index = fileValue.IndexOf('<');
                    if (index > 0)
                    {
                        fileValue = fileValue.Substring(index, fileValue.Length - index);
                    }

                    int workflowId;
                    var extension = Path.GetExtension(safeFileName).ToLowerInvariant();
                    var isXml = extension == ".xml";
                    if (isXml)
                    {
                        XNamespace xn = "urn:wexflow-schema";
                        var xdoc = XDocument.Parse(fileValue);
                        workflowId = int.Parse(((xdoc.Element(xn + "Workflow") ?? throw new InvalidOperationException())
                            .Attribute("id") ?? throw new InvalidOperationException()).Value);
                    }
                    else
                    {
                        var o = JObject.Parse(fileValue);
                        var wi = o.SelectToken("WorkflowInfo") ?? throw new InvalidOperationException();
                        workflowId = (int)wi.SelectToken("Id");
                    }

                    var isAuthorized = false;
                    if (user.UserProfile == Core.Db.UserProfile.SuperAdministrator)
                    {
                        isAuthorized = true;
                    }
                    else if (user.UserProfile == Core.Db.UserProfile.Administrator)
                    {
                        var existingWorkflow = WexflowServer.WexflowEngine.GetWorkflow(workflowId);
                        isAuthorized = existingWorkflow == null ||
                            WexflowServer.WexflowEngine.CheckUserWorkflow(user.GetDbId(), existingWorkflow.DbId);
                    }

                    if (!isAuthorized)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    if (isXml)
                    {
                        var id = await WexflowServer.WexflowEngine.SaveWorkflow(user.GetDbId(), user.UserProfile, fileValue, true);
                        res = id != "-1";

                        if (WexflowServer.WexflowEngine.EnableWorkflowsHotFolder)
                        {
                            if (res)
                            {
                                var workflowsFolder = WexflowServer.WexflowEngine.WorkflowsFolder;
                                var path = Path.GetFullPath(Path.Combine(workflowsFolder, safeFileName));
                                if (!IsPathUnderDirectory(path, workflowsFolder))
                                {
                                    return Nancy.HttpStatusCode.BadRequest;
                                }
                                var xdoc = XDocument.Parse(fileValue);
                                xdoc.Save(path);
                                ressr = new SaveResult { FilePath = path, Result = true };
                            }
                        }
                        else
                        {
                            ressr = new SaveResult { FilePath = null, Result = res };
                        }
                    }
                    else
                    {
                        ressr = await SaveJsonWorkflow(user, fileValue);
                        res = ressr.Result;
                    }

                    if (!res)
                    {
                        workflowId = -1;
                    }

                    var resStr = JsonConvert.SerializeObject(new { WorkflowId = workflowId, SaveResult = ressr });
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Deletes a workflow.
        /// </summary>
        private void DeleteWorkflow()
        {
            Post(GetPattern("delete"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var res = false;
                    int workflowId = int.Parse(Request.Query["w"].ToString());
                    var wf = WexflowServer.WexflowEngine.GetWorkflow(workflowId);

                    if (wf != null && IsAuthorizedForWorkflow(user, wf))
                    {
                        WexflowServer.WexflowEngine.DeleteWorkflow(wf.DbId);
                        res = true;
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Returns the execution graph of the workflow.
        /// </summary>
        private void GetExecutionGraph()
        {
            Get(GetPattern("graph/{id}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow((int)args.id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    IList<Node> nodes = new List<Node>();

                    foreach (var node in wf.ExecutionGraph.Nodes)
                    {
                        var task = wf.Tasks.FirstOrDefault(t => t.Id == node.Id);
                        var nodeName = $"Task {node.Id}{(task != null ? ": " + task.Description : "")}";

                        if (node is If)
                        {
                            nodeName = "If...EndIf";
                        }
                        else if (node is While)
                        {
                            nodeName = "While...EndWhile";
                        }
                        else if (node is Switch)
                        {
                            nodeName = "Switch...EndSwitch";
                        }

                        var nodeId = $"n{node.Id}";
                        var parentId = $"n{node.ParentId}";

                        nodes.Add(new Node(nodeId, nodeName, parentId));
                    }

                    var nodesStr = JsonConvert.SerializeObject(nodes);
                    var nodesBytes = Encoding.UTF8.GetBytes(nodesStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(nodesBytes, 0, nodesBytes.Length)
                    };
                }

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Returns the execution graph of the workflow as XML.
        /// </summary>
        private void GetExecutionGraphAsXml()
        {
            Get(GetPattern("graph-xml/{id}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var graph = "<ExecutionGraph />";
                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow((int)args.id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var xgraph = wf.XDoc.Descendants(wf.XNamespaceWf + "ExecutionGraph").FirstOrDefault();
                    if (xgraph != null)
                    {
                        var res = Regex.Replace(xgraph.ToString().Replace(" xmlns=\"urn:wexflow-schema\"", string.Empty), "( )(?:[^\\w>/])", "\t");
                        var builder = new StringBuilder();
                        var lines = res.Split('\n');
                        for (var i = 0; i < lines.Length; i++)
                        {
                            var line = lines[i];
                            _ = i < lines.Length - 1 ? builder.Append('\t').Append(line).Append('\n') : builder.Append('\t').Append(line);
                        }
                        graph = builder.ToString();
                    }
                }

                var graphStr = JsonConvert.SerializeObject(graph);
                var graphBytes = Encoding.UTF8.GetBytes(graphStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(graphBytes, 0, graphBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns the execution graph of the workflow as Blockly.
        /// </summary>
        private void GetExecutionGraphAsBlockly()
        {
            Get(GetPattern("graph-blockly/{id}"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var graph = "<xml />";
                Core.Workflow wf = WexflowServer.WexflowEngine.GetWorkflow((int)args.id);
                if (wf != null)
                {
                    if (!IsAuthorizedForWorkflow(user, wf))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    if (wf.ExecutionGraph != null)
                    {
                        var xml = ExecutionGraphToBlockly(wf.ExecutionGraph);
                        if (xml != null)
                        {
                            graph = xml.ToString();
                        }
                    }
                    else
                    {
                        var nodes = new List<Core.ExecutionGraph.Node>();
                        for (var i = 0; i < wf.Tasks.Length; i++)
                        {
                            var task = wf.Tasks[i];
                            nodes.Add(i == 0
                                ? new Core.ExecutionGraph.Node(task.Id, -1)
                                : new Core.ExecutionGraph.Node(task.Id, wf.Tasks[i - 1].Id));
                        }

                        var sgraph = new Core.ExecutionGraph.Graph(nodes, null, null, null, null);
                        var xml = ExecutionGraphToBlockly(sgraph);
                        if (xml != null)
                        {
                            graph = xml.ToString();
                        }
                    }
                }

                var graphStr = JsonConvert.SerializeObject(graph);
                var graphBytes = Encoding.UTF8.GetBytes(graphStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(graphBytes, 0, graphBytes.Length)
                };
            });
        }

        private XElement ExecutionGraphToBlockly(Core.ExecutionGraph.Graph graph)
        {
            if (graph != null)
            {
                var nodes = graph.Nodes;
                var xml = new XElement("xml");
                var startNode = GetStartupNode(nodes);
                var depth = 0;
                var block = NodeToBlockly(graph, startNode, nodes, startNode is If || startNode is While || startNode is Switch, false, ref depth);
                xml.Add(block);
                return xml;
            }

            return null;
        }

        private XElement NodeToBlockly(Core.ExecutionGraph.Graph graph, Core.ExecutionGraph.Node node, Core.ExecutionGraph.Node[] nodes, bool isFlowchart, bool isEvent, ref int depth)
        {
            var block = new XElement("block");

            if (nodes.Length != 0)
            {
                if (node is If @if)
                {
                    block.Add(new XAttribute("type", "if"), new XElement("field", new XAttribute("name", "IF"), @if.IfId));
                    var @do = new XElement("statement", new XAttribute("name", "DO"));
                    @do.Add(NodeToBlockly(graph, GetStartupNode(@if.DoNodes), @if.DoNodes, true, isEvent, ref depth));
                    block.Add(@do);
                    if (@if.ElseNodes != null && @if.ElseNodes.Length > 0)
                    {
                        var @else = new XElement("statement", new XAttribute("name", "ELSE"));
                        @else.Add(NodeToBlockly(graph, GetStartupNode(@if.ElseNodes), @if.ElseNodes, true, isEvent, ref depth));
                        block.Add(@else);
                    }
                    depth = 0;
                }
                else if (node is While @while)
                {
                    block.Add(new XAttribute("type", "while"), new XElement("field", new XAttribute("name", "WHILE"), @while.WhileId));
                    var @do = new XElement("statement", new XAttribute("name", "DO"));
                    @do.Add(NodeToBlockly(graph, GetStartupNode(@while.Nodes), @while.Nodes, true, isEvent, ref depth));
                    block.Add(@do);
                    depth = 0;
                }
                else if (node is Switch @switch)
                {
                    block.Add(new XAttribute("type", "switch"), new XElement("field", new XAttribute("name", "SWITCH"), @switch.SwitchId));
                    var @case = new XElement("statement", new XAttribute("name", "CASE"));
                    if (@switch.Cases.Length > 0)
                    {
                        var xcases = SwitchCasesToBlockly(graph, @switch.Cases[0], 0, @switch.Cases.Length > 1 ? @switch.Cases[1] : null, @switch, true, isEvent, ref depth);
                        @case.Add(xcases);
                    }
                    block.Add(@case);
                    if (@switch.Default != null && @switch.Default.Length > 0)
                    {
                        var @default = new XElement("statement", new XAttribute("name", "DEFAULT"));
                        @default.Add(NodeToBlockly(graph, GetStartupNode(@switch.Default), @switch.Default, true, isEvent, ref depth));
                        block.Add(@default);
                    }
                    depth = 0;
                }
                else
                {
                    block.Add(new XAttribute("type", "task"), new XElement("field", new XAttribute("name", "TASK"), node.Id));
                    if (isFlowchart || isEvent)
                    {
                        depth++;
                    }
                }

                if (isFlowchart && depth == 0)
                {
                    isFlowchart = false;
                }

                var childNode = nodes.FirstOrDefault(n => n.ParentId == node.Id);
                if (childNode != null)
                {
                    block.Add(new XElement("next", NodeToBlockly(graph, childNode, nodes, isFlowchart, isEvent, ref depth)));
                }
                else if (!isFlowchart && !isEvent)
                {
                    var lastNode = graph.Nodes.LastOrDefault();

                    if (lastNode?.Id == node.Id && lastNode?.Depth == node.Depth)
                    {
                        block.Add(new XElement("next",
                        new XElement("block", new XAttribute("type", "onSuccess"), new XElement("statement", new XAttribute("name", "ON_SUCCESS"), NodeToBlockly(graph, GetStartupNode((graph.OnSuccess ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes), (graph.OnSuccess ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes, false, true, ref depth))
                            , new XElement("next",
                                new XElement("block", new XAttribute("type", "onWarning"), new XElement("statement", new XAttribute("name", "ON_WARNING"), NodeToBlockly(graph, GetStartupNode((graph.OnWarning ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes), (graph.OnWarning ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes, false, true, ref depth))
                                , new XElement("next",
                                new XElement("block", new XAttribute("type", "onError"), new XElement("statement", new XAttribute("name", "ON_ERROR"), NodeToBlockly(graph, GetStartupNode((graph.OnError ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes), (graph.OnError ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes, false, true, ref depth))
                                , new XElement("next",
                                new XElement("block", new XAttribute("type", "onRejected"), new XElement("statement", new XAttribute("name", "ON_REJECTED"), NodeToBlockly(graph, GetStartupNode((graph.OnRejected ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes), (graph.OnRejected ?? new Core.ExecutionGraph.GraphEvent(Array.Empty<Core.ExecutionGraph.Node>())).Nodes, false, true, ref depth))
                                ))))))
                            )));
                    }
                }
            }

            return block.Attribute("type") == null ? null : block;
        }

        private XElement SwitchCasesToBlockly(Core.ExecutionGraph.Graph graph, Case @case, int caseIndex, Case nextCase, Switch @switch, bool isFlowchart, bool isEvent, ref int depth)
        {
            var xscase = new XElement("block", new XAttribute("type", "case"), new XElement("field", new XAttribute("name", "CASE_VALUE"), @case.Value));
            xscase.Add(new XElement("statement", new XAttribute("name", "CASE"), NodeToBlockly(graph, GetStartupNode(@case.Nodes), @case.Nodes, isFlowchart, isEvent, ref depth)));
            if (nextCase != null)
            {
                caseIndex++;
                xscase.Add(new XElement("next", SwitchCasesToBlockly(graph, nextCase, caseIndex, @switch.Cases.Length > caseIndex + 1 ? @switch.Cases[caseIndex + 1] : null, @switch, isFlowchart, isEvent, ref depth)));
            }
            return xscase;
        }

        private Core.ExecutionGraph.Node GetStartupNode(IEnumerable<Core.ExecutionGraph.Node> nodes)
        {
            return nodes.FirstOrDefault(n => n.ParentId == Core.Workflow.START_ID);
        }

        /// <summary>
        /// Returns status count.
        /// </summary>
        private void GetStatusCount()
        {
            Get(GetPattern("status-count"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var statusCount = WexflowServer.WexflowEngine.GetStatusCount();
                var sc = new StatusCount
                {
                    PendingCount = statusCount.PendingCount,
                    RunningCount = statusCount.RunningCount,
                    DoneCount = statusCount.DoneCount,
                    FailedCount = statusCount.FailedCount,
                    WarningCount = statusCount.WarningCount,
                    DisabledCount = statusCount.DisabledCount,
                    RejectedCount = statusCount.RejectedCount,
                    StoppedCount = statusCount.StoppedCount
                };

                var scStr = JsonConvert.SerializeObject(sc);
                var scBytes = Encoding.UTF8.GetBytes(scStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(scBytes, 0, scBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns a user from his username.
        /// </summary>
        private void GetUser()
        {
            Get(GetPattern("user"), args =>
            {
                var caller = GetAuthenticatedUser(Context);
                if (caller == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string username = Request.Query["username"].ToString();
                var isSelf = string.Equals(caller.Username, username, StringComparison.OrdinalIgnoreCase);

                if (!isSelf && !IsAdmin(caller))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var user = WexflowServer.WexflowEngine.GetUser(username);
                var dateTimeFormat = WexflowServer.Config["DateTimeFormat"];

                if (user != null)
                {
                    var u = new User
                    {
                        Id = user.GetDbId(),
                        Username = user.Username,
                        UserProfile = (UserProfile)(int)user.UserProfile,
                        Email = user.Email,
                        CreatedOn = user.CreatedOn.ToString(dateTimeFormat),
                        ModifiedOn = user.ModifiedOn.ToString(dateTimeFormat)
                    };

                    var uStr = JsonConvert.SerializeObject(u);
                    var uBytes = Encoding.UTF8.GetBytes(uStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(uBytes, 0, uBytes.Length)
                    };
                }

                return new Response
                {
                    ContentType = "application/json"
                };
            });
        }

        /// <summary>
        /// Searches for users.
        /// </summary>
        private void SearchUsers()
        {
            Get(GetPattern("search-users"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["keyword"].ToString();
                int uo = int.Parse(Request.Query["uo"].ToString());

                var users = WexflowServer.WexflowEngine.GetUsers(keyword, (UserOrderBy)uo);
                var dateTimeFormat = WexflowServer.Config["DateTimeFormat"];

                var q = users.Select(u => new User
                {
                    Id = u.GetDbId(),
                    Username = u.Username,
                    UserProfile = (UserProfile)(int)u.UserProfile,
                    Email = u.Email,
                    CreatedOn = u.CreatedOn.ToString(dateTimeFormat),
                    ModifiedOn = u.ModifiedOn.ToString(dateTimeFormat)
                }).ToArray();

                var qStr = JsonConvert.SerializeObject(q);
                var qBytes = Encoding.UTF8.GetBytes(qStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(qBytes, 0, qBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns non restricted users.
        /// </summary>
        private void GetNonRestrictedUsers()
        {
            Get(GetPattern("non-restricted-users"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var users = WexflowServer.WexflowEngine.GetNonRestrictedUsers();
                var dateTimeFormat = WexflowServer.Config["DateTimeFormat"];

                var q = users.Select(u => new User
                {
                    Id = u.GetDbId(),
                    Username = u.Username,
                    UserProfile = (UserProfile)(int)u.UserProfile,
                    Email = u.Email,
                    CreatedOn = u.CreatedOn.ToString(dateTimeFormat),
                    ModifiedOn = u.ModifiedOn.ToString(dateTimeFormat)
                }).ToArray();

                var qStr = JsonConvert.SerializeObject(q);
                var qBytes = Encoding.UTF8.GetBytes(qStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(qBytes, 0, qBytes.Length)
                };
            });
        }

        /// <summary>
        /// Searches for administrators.
        /// </summary>
        private void SearchAdministrators()
        {
            Get(GetPattern("search-admins"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["keyword"].ToString();
                int uo = int.Parse(Request.Query["uo"].ToString());

                var users = WexflowServer.WexflowEngine.GetAdministrators(keyword, (UserOrderBy)uo);
                var dateTimeFormat = WexflowServer.Config["DateTimeFormat"];

                var q = users.Select(u => new User
                {
                    Id = u.GetDbId(),
                    Username = u.Username,
                    UserProfile = (UserProfile)(int)u.UserProfile,
                    Email = u.Email,
                    CreatedOn = u.CreatedOn.ToString(dateTimeFormat),
                    ModifiedOn = u.ModifiedOn.ToString(dateTimeFormat)
                }).ToArray();

                var qStr = JsonConvert.SerializeObject(q);
                var qBytes = Encoding.UTF8.GetBytes(qStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(qBytes, 0, qBytes.Length)
                };
            });
        }

        /// <summary>
        /// Saves user workflow relations.
        /// </summary>
        private void SaveUserWorkflows()
        {
            Post(GetPattern("save-user-workflows"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null || user.UserProfile != Core.Db.UserProfile.SuperAdministrator)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);

                    var userId = o.Value<string>("UserId");
                    var jArray = o.Value<JArray>("UserWorkflows");
                    WexflowServer.WexflowEngine.DeleteUserWorkflowRelations(userId);
                    foreach (var item in jArray.Cast<JObject>())
                    {
                        var workflowId = item.Value<string>("WorkflowId");
                        WexflowServer.WexflowEngine.InsertUserWorkflowRelation(userId, workflowId);
                    }

                    var resStr = JsonConvert.SerializeObject(true);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(@"An error occured while saving workflow relations: {0}", e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Returns user workflows.
        /// </summary>
        private void GetUserWorkflows()
        {
            Get(GetPattern("user-workflows"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null || user.UserProfile != Core.Db.UserProfile.SuperAdministrator)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string userId = Request.Query["u"].ToString();
                var res = Array.Empty<WorkflowInfo>();

                try
                {
                    Core.Workflow[] workflows = WexflowServer.WexflowEngine.GetUserWorkflows(userId);
                    res = workflows
                        .ToList()
                        .Select(wf => new WorkflowInfo(wf.DbId, wf.Id, wf.InstanceId, wf.Name, wf.FilePath,
                        (LaunchType)wf.LaunchType, wf.IsEnabled, wf.IsApproval, wf.EnableParallelJobs, wf.IsWaitingForApproval, wf.Description, wf.IsRunning, wf.IsPaused,
                        wf.Period.ToString(@"dd\.hh\:mm\:ss"), wf.CronExpression,
                        wf.IsExecutionGraphEmpty
                       , wf.LocalVariables.Select(v => new Contracts.Variable { Key = v.Key, Value = v.Value }).ToArray()
                       , wf.StartedOn.ToString(WexflowServer.Config["DateTimeFormat"])
                       , wf.RetryCount
                       , wf.RetryTimeout
                       , wf.JobStatus
                       ))
                        .ToArray();
                }
                catch (Exception e)
                {
                    Console.WriteLine(@"An error occured while retrieving user workflows: {0}", e);
                }

                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Inserts a user.
        /// </summary>
        private void InsertUser()
        {
            Post(GetPattern("insert-user"), args =>
            {
                try
                {
                    var caller = GetAuthenticatedUser(Context);
                    if (caller == null || caller.UserProfile != Core.Db.UserProfile.SuperAdministrator)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);
                    var username = o.Value<string>("username");
                    var password = o.Value<string>("password");
                    var userProfileValue = o.Value<int?>("up");
                    var email = o.Value<string>("email");

                    if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) || !userProfileValue.HasValue || !Enum.IsDefined(typeof(Core.Db.UserProfile), userProfileValue.Value))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    WexflowServer.WexflowEngine.InsertUser(username, password, (Core.Db.UserProfile)userProfileValue.Value, email);

                    var resStr = JsonConvert.SerializeObject(true);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Updates a user.
        /// </summary>
        private void UpdateUser()
        {
            Post(GetPattern("update-user"), args =>
            {
                try
                {
                    var caller = GetAuthenticatedUser(Context);
                    if (!IsAdmin(caller))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);
                    var userId = o.Value<string>("userId");
                    var username = o.Value<string>("username");
                    var password = o.Value<string>("password");
                    var userProfileValue = o.Value<int?>("up");
                    var email = o.Value<string>("email");

                    if (string.IsNullOrWhiteSpace(userId) || !userProfileValue.HasValue || !Enum.IsDefined(typeof(Core.Db.UserProfile), userProfileValue.Value))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    var requestedProfile = (Core.Db.UserProfile)userProfileValue.Value;
                    var targetUser = WexflowServer.WexflowEngine.GetUserById(userId);
                    if (targetUser == null)
                    {
                        return Nancy.HttpStatusCode.NotFound;
                    }

                    if (caller.UserProfile == Core.Db.UserProfile.Administrator &&
                        (targetUser.UserProfile == Core.Db.UserProfile.SuperAdministrator || requestedProfile == Core.Db.UserProfile.SuperAdministrator))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    WexflowServer.WexflowEngine.UpdateUser(userId, username, password, requestedProfile, email);

                    var resStr = JsonConvert.SerializeObject(true);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Updates the username, the email and the user profile of a user.
        /// </summary>
        private void UpdateUsernameAndEmailAndUserProfile()
        {
            Post(GetPattern("update-username-email-user-profile"), args =>
            {
                try
                {
                    var caller = GetAuthenticatedUser(Context);
                    if (!IsAdmin(caller))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);
                    var userId = o.Value<string>("userId");
                    var username = o.Value<string>("username");
                    var email = o.Value<string>("email");
                    var upValue = o.Value<int?>("up");

                    if (string.IsNullOrWhiteSpace(userId) || !upValue.HasValue || !Enum.IsDefined(typeof(Core.Db.UserProfile), upValue.Value))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    var requestedProfile = (Core.Db.UserProfile)upValue.Value;
                    var targetUser = WexflowServer.WexflowEngine.GetUserById(userId);
                    if (targetUser == null)
                    {
                        return Nancy.HttpStatusCode.NotFound;
                    }

                    if (caller.UserProfile == Core.Db.UserProfile.Administrator &&
                        (targetUser.UserProfile == Core.Db.UserProfile.SuperAdministrator || requestedProfile == Core.Db.UserProfile.SuperAdministrator))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    WexflowServer.WexflowEngine.UpdateUsernameAndEmailAndUserProfile(userId, username, email, upValue.Value);

                    var resStr = JsonConvert.SerializeObject(true);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Deletes a user.
        /// </summary>
        private void DeleteUser()
        {
            Post(GetPattern("delete-user"), args =>
            {
                try
                {
                    var caller = GetAuthenticatedUser(Context);
                    if (!IsAdmin(caller))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);
                    var username = o.Value<string>("username");
                    var password = o.Value<string>("password");

                    if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    var targetUser = WexflowServer.WexflowEngine.GetUser(username);
                    if (targetUser == null)
                    {
                        return Nancy.HttpStatusCode.NotFound;
                    }

                    if (caller.UserProfile == Core.Db.UserProfile.Administrator &&
                        targetUser.UserProfile == Core.Db.UserProfile.SuperAdministrator)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    WexflowServer.WexflowEngine.DeleteUser(username, password);

                    var resStr = JsonConvert.SerializeObject(true);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Initiates a two-step password reset by emailing a single-use confirmation link.
        /// </summary>
        private void ResetPassword()
        {
            Post(GetPattern("reset-password"), args =>
            {
                var username = (string)Request.Query["u"];
                var clientIp = AuthRateLimiter.GetClientIp(Request);

                if (string.IsNullOrWhiteSpace(username))
                {
                    return Response.AsJson(false);
                }

                if (!AuthRateLimiter.TryConsumeResetQuota(username, clientIp, out var retryAfterSeconds))
                {
                    return Response.AsJson(false, (Nancy.HttpStatusCode)429)
                        .WithHeader("Retry-After", retryAfterSeconds.ToString(CultureInfo.InvariantCulture));
                }

                var adminUrl = GetConfiguredAdminUrl();
                if (adminUrl == null)
                {
                    Logger.Info("Password reset email skipped: 'AdminUrl' is missing or invalid in App.config. Configure an absolute http/https URL (e.g., <add key=\"AdminUrl\" value=\"https://your-real-host\"/>).");
                    return Response.AsJson(true);
                }

                var user = WexflowServer.WexflowEngine.GetUser(username);

                if (user != null && !string.IsNullOrEmpty(user.Email))
                {
                    try
                    {
                        var token = AuthRateLimiter.IssuePasswordResetToken(user.Username);
                        var resetLink = BuildPasswordResetLink(adminUrl, token);
                        var lifetimeMinutes = int.TryParse(ConfigurationManager.AppSettings["ResetTokenLifetimeMinutes"], out var mins) && mins > 0
                            ? mins
                            : 30;

                        var subject = $"Wexflow - Password reset for user {user.Username}";
                        var body = $"A password reset was requested for your Wexflow account ({user.Username}).\n\n" +
                                   $"Open the following link within {lifetimeMinutes} minutes to set a new password:\n{resetLink}\n\n" +
                                   "If you did not request this reset, you can safely ignore this email. Your password has not been changed.";

                        var host = ConfigurationManager.AppSettings["Smtp.Host"];
                        var port = int.Parse(ConfigurationManager.AppSettings["Smtp.Port"] ?? throw new InvalidOperationException("Smtp.Port setting not found"));
                        var enableSsl = bool.Parse(ConfigurationManager.AppSettings["Smtp.EnableSsl"] ?? throw new InvalidOperationException("Smtp.EnableSsl setting not found"));
                        var smtpUser = ConfigurationManager.AppSettings["Smtp.User"];
                        var smtpPassword = ConfigurationManager.AppSettings["Smtp.Password"];
                        var from = ConfigurationManager.AppSettings["Smtp.From"];

                        Send(host, port, enableSsl, smtpUser, smtpPassword, user.Email, from, subject, body);
                    }
                    catch (Exception e)
                    {
                        Logger.ErrorFormat("Error while sending password reset email for user {0}", e, username);
                        return Response.AsJson(false);
                    }
                }

                // Always return true when no SMTP error occurred to prevent username/email enumeration
                return Response.AsJson(true);
            });
        }

        /// <summary>
        /// Completes a password reset using a single-use token and sets a new password.
        /// </summary>
        private void ConfirmPasswordReset()
        {
            Post(GetPattern("confirm-password-reset"), args =>
            {
                try
                {
                    var clientIp = AuthRateLimiter.GetClientIp(Request);
                    if (!AuthRateLimiter.TryConsumeConfirmQuota(clientIp, out var retryAfterSeconds))
                    {
                        return Response.AsJson(false, (Nancy.HttpStatusCode)429)
                            .WithHeader("Retry-After", retryAfterSeconds.ToString(CultureInfo.InvariantCulture));
                    }

                    string json;
                    using (var reader = new StreamReader(Request.Body, Encoding.UTF8))
                    {
                        json = reader.ReadToEnd();
                    }

                    var o = JObject.Parse(json);
                    var token = o.Value<string>("token");
                    var newPassword = o.Value<string>("newPassword");

                    if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 12)
                    {
                        return Response.AsJson(false, Nancy.HttpStatusCode.BadRequest);
                    }

                    if (!AuthRateLimiter.TryConsumePasswordResetToken(token, out var username))
                    {
                        return Response.AsJson(false, Nancy.HttpStatusCode.BadRequest);
                    }

                    var user = WexflowServer.WexflowEngine.GetUser(username);
                    if (user == null)
                    {
                        return Response.AsJson(false, Nancy.HttpStatusCode.BadRequest);
                    }

                    var newPasswordHash = Db.HashPassword(newPassword);
                    WexflowServer.WexflowEngine.UpdatePassword(username, newPasswordHash);
                    AuthRateLimiter.ResetLoginAttempts(username, clientIp);

                    return Response.AsJson(true);
                }
                catch (Exception e)
                {
                    Logger.Error("Error while confirming password reset.", e);
                    return Response.AsJson(false);
                }
            });
        }

        private static readonly HashSet<string> PlaceholderHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "your-wexflow-host",
            "wexflow.example.com",
            "example.com"
        };

        private static string GetConfiguredAdminUrl()
        {
            var configuredAdminUrl = ConfigurationManager.AppSettings["AdminUrl"];
            if (string.IsNullOrWhiteSpace(configuredAdminUrl))
            {
                return null;
            }

            configuredAdminUrl = configuredAdminUrl.Trim();
            if (!Uri.TryCreate(configuredAdminUrl, UriKind.Absolute, out var adminUri) ||
                (adminUri.Scheme != Uri.UriSchemeHttp && adminUri.Scheme != Uri.UriSchemeHttps) ||
                PlaceholderHosts.Contains(adminUri.Host))
            {
                return null;
            }

            return configuredAdminUrl.TrimEnd('/');
        }

        private static string BuildPasswordResetLink(string adminUrl, string token)
        {
            var encodedToken = Uri.EscapeDataString(token);
            return $"{adminUrl}/forgot-password.html?token={encodedToken}";
        }

        /// <summary>
        /// Sends an email.
        /// </summary>
        private void Send(string host, int port, bool enableSsl, string user, string password, string to, string from, string subject, string body)
        {
            var smtp = new SmtpClient
            {
                Host = host,
                Port = port,
                EnableSsl = enableSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Credentials = new NetworkCredential(user, password)
            };

            using (var msg = new MailMessage())
            {
                msg.From = new MailAddress(from);
                msg.To.Add(new MailAddress(to));
                msg.Subject = subject;
                msg.Body = body;

                smtp.Send(msg);
            }
        }

        /// <summary>
        /// Searches for history entries.
        /// </summary>
        private void SearchHistoryEntriesByPageOrderBy()
        {
            Get(GetPattern("search-history-entries-by-page-order-by"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["s"].ToString();
                double from = double.Parse(Request.Query["from"].ToString());
                double to = double.Parse(Request.Query["to"].ToString());
                int page = int.Parse(Request.Query["page"].ToString());
                int entriesCount = int.Parse(Request.Query["entriesCount"].ToString());
                int heo = int.Parse(Request.Query["heo"].ToString());

                var baseDate = new DateTime(1970, 1, 1);
                var fromDate = baseDate.AddMilliseconds(from);
                var toDate = baseDate.AddMilliseconds(to);

                var entries = WexflowServer.WexflowEngine.GetHistoryEntries(keyword, fromDate, toDate, page,
                    entriesCount, (EntryOrderBy)heo);

                var q = entries.Select(e =>
                   new Contracts.HistoryEntry
                   {
                       Id = e.GetDbId(),
                       WorkflowId = e.WorkflowId,
                       Name = e.Name,
                       LaunchType = (LaunchType)(int)e.LaunchType,
                       Description = e.Description,
                       Status = (Contracts.Status)(int)e.Status,
                       StatusDate = e.StatusDate.ToString(WexflowServer.Config["DateTimeFormat"])
                   }).ToArray();

                var qStr = JsonConvert.SerializeObject(q);
                var qBytes = Encoding.UTF8.GetBytes(qStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(qBytes, 0, qBytes.Length)
                };
            });
        }

        /// <summary>
        /// Searches for entries.
        /// </summary>
        private void SearchEntriesByPageOrderBy()
        {
            Get(GetPattern("search-entries-by-page-order-by"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["s"].ToString();
                double from = double.Parse(Request.Query["from"].ToString());
                double to = double.Parse(Request.Query["to"].ToString());
                int page = int.Parse(Request.Query["page"].ToString());
                int entriesCount = int.Parse(Request.Query["entriesCount"].ToString());
                int heo = int.Parse(Request.Query["heo"].ToString());

                var baseDate = new DateTime(1970, 1, 1);
                var fromDate = baseDate.AddMilliseconds(from);
                var toDate = baseDate.AddMilliseconds(to);

                var entries = WexflowServer.WexflowEngine.GetEntries(keyword, fromDate, toDate, page, entriesCount, (EntryOrderBy)heo);

                var q = entries.Select(e =>
                    new Contracts.Entry
                    {
                        Id = e.GetDbId(),
                        WorkflowId = e.WorkflowId,
                        Name = e.Name,
                        LaunchType = (LaunchType)(int)e.LaunchType,
                        Description = e.Description,
                        Status = (Contracts.Status)(int)e.Status,
                        StatusDate = e.StatusDate.ToString(WexflowServer.Config["DateTimeFormat"])
                    }).ToArray();

                var qStr = JsonConvert.SerializeObject(q);
                var qBytes = Encoding.UTF8.GetBytes(qStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(qBytes, 0, qBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns history entries count by keyword and date filter.
        /// </summary>
        private void GetHistoryEntriesCountByDate()
        {
            Get(GetPattern("history-entries-count-by-date"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["s"].ToString();
                double from = double.Parse(Request.Query["from"].ToString());
                double to = double.Parse(Request.Query["to"].ToString());

                var baseDate = new DateTime(1970, 1, 1);
                var fromDate = baseDate.AddMilliseconds(from);
                var toDate = baseDate.AddMilliseconds(to);
                var count = WexflowServer.WexflowEngine.GetHistoryEntriesCount(keyword, fromDate, toDate);

                var countStr = JsonConvert.SerializeObject(count);
                var countBytes = Encoding.UTF8.GetBytes(countStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(countBytes, 0, countBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns entries count by keyword and date filter.
        /// </summary>
        private void GetEntriesCountByDate()
        {
            Get(GetPattern("entries-count-by-date"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["s"].ToString();
                double from = double.Parse(Request.Query["from"].ToString());
                double to = double.Parse(Request.Query["to"].ToString());

                var baseDate = new DateTime(1970, 1, 1);
                var fromDate = baseDate.AddMilliseconds(from);
                var toDate = baseDate.AddMilliseconds(to);
                var count = WexflowServer.WexflowEngine.GetEntriesCount(keyword, fromDate, toDate);

                var countStr = JsonConvert.SerializeObject(count);
                var countBytes = Encoding.UTF8.GetBytes(countStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(countBytes, 0, countBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns history entry min date.
        /// </summary>
        private void GetHistoryEntryStatusDateMin()
        {
            Get(GetPattern("history-entry-status-date-min"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var date = WexflowServer.WexflowEngine.GetHistoryEntryStatusDateMin();
                var baseDate = new DateTime(1970, 1, 1);
                var d = (date - baseDate).TotalMilliseconds;

                var dStr = JsonConvert.SerializeObject(d);
                var dBytes = Encoding.UTF8.GetBytes(dStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(dBytes, 0, dBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns history entry max date.
        /// </summary>
        private void GetHistoryEntryStatusDateMax()
        {
            Get(GetPattern("history-entry-status-date-max"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var date = WexflowServer.WexflowEngine.GetHistoryEntryStatusDateMax();
                var baseDate = new DateTime(1970, 1, 1);
                var d = (date - baseDate).TotalMilliseconds;

                var dStr = JsonConvert.SerializeObject(d);
                var dBytes = Encoding.UTF8.GetBytes(dStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(dBytes, 0, dBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns entry min date.
        /// </summary>
        private void GetEntryStatusDateMin()
        {
            Get(GetPattern("entry-status-date-min"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var date = WexflowServer.WexflowEngine.GetEntryStatusDateMin();
                var baseDate = new DateTime(1970, 1, 1);
                var d = (date - baseDate).TotalMilliseconds;

                var dStr = JsonConvert.SerializeObject(d);
                var dBytes = Encoding.UTF8.GetBytes(dStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(dBytes, 0, dBytes.Length)
                };
            });
        }

        /// <summary>
        /// Returns entry max date.
        /// </summary>
        private void GetEntryStatusDateMax()
        {
            Get(GetPattern("entry-status-date-max"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                var date = WexflowServer.WexflowEngine.GetEntryStatusDateMax();
                var baseDate = new DateTime(1970, 1, 1);
                var d = (date - baseDate).TotalMilliseconds;

                var dStr = JsonConvert.SerializeObject(d);
                var dBytes = Encoding.UTF8.GetBytes(dStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(dBytes, 0, dBytes.Length)
                };
            });
        }

        /// <summary>
        /// Deletes workflows.
        /// </summary>
        private void DeleteWorkflows()
        {
            Post(GetPattern("delete-workflows"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var res = false;

                    var o = JObject.Parse(json);
                    var workflowDbIds = JsonConvert.DeserializeObject<string[]>(((JArray)o.SelectToken("WorkflowsToDelete") ?? throw new InvalidOperationException()).ToString());

                    if (user.UserProfile == Core.Db.UserProfile.SuperAdministrator)
                    {
                        res = WexflowServer.WexflowEngine.DeleteWorkflows(workflowDbIds);
                    }
                    else if (user.UserProfile == Core.Db.UserProfile.Administrator)
                    {
                        var tres = true;
                        foreach (var id in workflowDbIds)
                        {
                            var check = WexflowServer.WexflowEngine.CheckUserWorkflow(user.GetDbId(), id);
                            if (check)
                            {
                                try
                                {
                                    WexflowServer.WexflowEngine.DeleteWorkflow(id);
                                }
                                catch (Exception e)
                                {
                                    Console.WriteLine(e);
                                    tres = false;
                                }
                            }
                        }
                        res = tres;
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Returns entry logs.
        /// </summary>
        private void GetEntryLogs()
        {
            Get(GetPattern("entry-logs"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    string entryId = Request.Query["id"].ToString();
                    var res = WexflowServer.WexflowEngine.GetEntryLogs(entryId);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(string.Empty);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Returns an entry from workflowId and jobId.
        /// </summary>
        private void GetEntry()
        {
            Get(GetPattern("entry"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var workflowId = int.Parse(Request.Query["w"].ToString());
                    var jobIdStr = Request.Query["i"].HasValue ? Request.Query["i"].Value : string.Empty;

                    Contracts.Entry res = null;
                    Core.Db.Entry e;

                    if (!string.IsNullOrEmpty(jobIdStr))
                    {
                        var jobId = Guid.Parse(jobIdStr);
                        e = WexflowServer.WexflowEngine.GetEntry(workflowId, jobId);
                    }
                    else
                    {
                        e = WexflowServer.WexflowEngine.GetEntry(workflowId);
                    }

                    if (e != null)
                    {
                        res = new Contracts.Entry
                        {
                            Id = e.GetDbId(),
                            WorkflowId = e.WorkflowId,
                            Name = e.Name,
                            LaunchType = (LaunchType)(int)e.LaunchType,
                            Description = e.Description,
                            Status = (Contracts.Status)(int)e.Status,
                            StatusDate = e.StatusDate.ToString(WexflowServer.Config["DateTimeFormat"])
                        };
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(string.Empty);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Returns history entry logs.
        /// </summary>
        private void GetHistoryEntryLogs()
        {
            Get(GetPattern("history-entry-logs"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (user == null)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    string entryId = Request.Query["id"].ToString();
                    var res = WexflowServer.WexflowEngine.GetHistoryEntryLogs(entryId);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(string.Empty);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Returns human readable file size.
        /// </summary>
        private string GetFileSize(string filePath)
        {
            if (File.Exists(filePath))
            {
                string[] sizes = { "B", "KB", "MB", "GB", "TB" };
                double len = new FileInfo(filePath).Length;
                var order = 0;
                while (len >= 1024 && order < sizes.Length - 1)
                {
                    order++;
                    len /= 1024;
                }

                var result = string.Format(CultureInfo.InvariantCulture.NumberFormat, "{0:0.##} {1}", len, sizes[order]);
                return result;
            }

            return string.Empty;
        }

        /// <summary>
        /// Uploads a version.
        /// </summary>
        private void UploadVersion()
        {
            Post(GetPattern("upload-version"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var rawRecordId = (string)Request.Query["r"];
                    var recordId = string.IsNullOrWhiteSpace(rawRecordId)
                        ? string.Empty
                        : Path.GetFileName(rawRecordId);

                    if (string.IsNullOrWhiteSpace(recordId))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    var ressr = new SaveResult { FilePath = string.Empty, FileName = string.Empty, Result = false };

                    var file = Request.Files.SingleOrDefault();
                    if (file == null)
                    {
                        var emptyResBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(ressr));
                        return new Response
                        {
                            ContentType = "application/json",
                            Contents = s => s.Write(emptyResBytes, 0, emptyResBytes.Length)
                        };
                    }

                    var safeFileName = Path.GetFileName(file.Name);
                    if (string.IsNullOrWhiteSpace(safeFileName))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    byte[] fileBytes;
                    using (var ms = new MemoryStream())
                    {
                        file.Value.CopyTo(ms);
                        fileBytes = ms.ToArray();
                    }

                    var guid = Guid.NewGuid().ToString();
                    var dir = Path.GetFullPath(Path.Combine(WexflowServer.WexflowEngine.RecordsTempFolder, WexflowServer.WexflowEngine.DbFolderName, recordId, guid));
                    var filePath = Path.GetFullPath(Path.Combine(dir, safeFileName));

                    if (!IsPathUnderDirectory(dir, WexflowServer.WexflowEngine.RecordsTempFolder) ||
                        !IsPathUnderDirectory(filePath, WexflowServer.WexflowEngine.RecordsTempFolder))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    if (!Directory.Exists(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    File.WriteAllBytes(filePath, fileBytes);
                    ressr.Result = true;
                    ressr.FilePath = filePath;
                    ressr.FileName = Path.GetFileName(filePath);
                    ressr.FileSize = GetFileSize(filePath);

                    var resStr = JsonConvert.SerializeObject(ressr);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(new SaveResult { FilePath = string.Empty, Result = false });
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Downloads a file.
        /// </summary>
        private void DownloadFile()
        {
            Get(GetPattern("download-file"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var p = Request.Query["p"];
                    string requestedPath = p != null && p.HasValue ? (string)p.Value : null;
                    if (string.IsNullOrWhiteSpace(requestedPath))
                    {
                        return Nancy.HttpStatusCode.BadRequest;
                    }

                    var fullPath = Path.GetFullPath(requestedPath);

                    var isAllowed = IsPathUnderDirectory(fullPath, WexflowServer.WexflowEngine.RecordsFolder) ||
                                    IsPathUnderDirectory(fullPath, WexflowServer.WexflowEngine.RecordsTempFolder);

                    if (!isAllowed)
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    if (!File.Exists(fullPath))
                    {
                        return Nancy.HttpStatusCode.NotFound;
                    }

                    var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var fileName = Path.GetFileName(fullPath).Replace("\"", string.Empty);

                    var response = new StreamResponse(() => file, MimeTypes.GetMimeType(fileName));
                    return response.AsAttachment(fileName);
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Deletes a temp version file.
        /// </summary>
        private void DeleteTempVersionFile()
        {
            Post(GetPattern("delete-temp-version-file"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var res = false;
                    string path = Request.Query["p"].ToString();

                    if (IsPathUnderDirectory(path, WexflowServer.WexflowEngine.RecordsTempFolder))
                    {
                        var fullPath = Path.GetFullPath(path);
                        if (File.Exists(fullPath))
                        {
                            File.Delete(fullPath);
                            res = true;

                            var parentDir = Path.GetDirectoryName(fullPath);
                            if (parentDir != null && IsPathUnderDirectory(parentDir, WexflowServer.WexflowEngine.RecordsTempFolder) && WexflowEngine.IsDirectoryEmpty(parentDir))
                            {
                                Directory.Delete(parentDir);
                                var recordTempDir = Directory.GetParent(parentDir)?.FullName;
                                if (recordTempDir != null && IsPathUnderDirectory(recordTempDir, WexflowServer.WexflowEngine.RecordsTempFolder) && WexflowEngine.IsDirectoryEmpty(recordTempDir))
                                {
                                    Directory.Delete(recordTempDir);
                                }
                            }
                        }
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Deletes temp version files.
        /// </summary>
        private void DeleteTempVersionFiles()
        {
            Post(GetPattern("delete-temp-version-files"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var res = true;
                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);
                    var versions = JsonConvert.DeserializeObject<Contracts.Version[]>(o.Value<JArray>("Versions").ToString());

                    foreach (var version in versions)
                    {
                        var path = version.FilePath;

                        try
                        {
                            if (IsPathUnderDirectory(path, WexflowServer.WexflowEngine.RecordsTempFolder))
                            {
                                var fullPath = Path.GetFullPath(path);
                                if (File.Exists(fullPath))
                                {
                                    File.Delete(fullPath);

                                    var parentDir = Path.GetDirectoryName(fullPath);
                                    if (parentDir != null && IsPathUnderDirectory(parentDir, WexflowServer.WexflowEngine.RecordsTempFolder) && WexflowEngine.IsDirectoryEmpty(parentDir))
                                    {
                                        Directory.Delete(parentDir);
                                        var recordTempDir = Directory.GetParent(parentDir)?.FullName;
                                        if (recordTempDir != null && IsPathUnderDirectory(recordTempDir, WexflowServer.WexflowEngine.RecordsTempFolder) && WexflowEngine.IsDirectoryEmpty(recordTempDir))
                                        {
                                            Directory.Delete(recordTempDir);
                                        }
                                    }
                                }
                            }
                        }
                        catch (Exception e)
                        {
                            Console.WriteLine(e);
                            res = false;
                        }
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Saves a record.
        /// </summary>
        private void SaveRecord()
        {
            Post(GetPattern("save-record"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var o = JObject.Parse(json);

                    var id = o.Value<string>("Id");
                    var name = o.Value<string>("Name");
                    var description = o.Value<string>("Description");
                    var startDate = o.Value<string>("StartDate");
                    var endDate = o.Value<string>("EndDate");
                    var comments = o.Value<string>("Comments");
                    var approved = o.Value<bool>("Approved");
                    var managerComments = o.Value<string>("ManagerComments");
                    var modifiedBy = o.Value<string>("ModifiedBy");
                    var modifiedOn = o.Value<string>("ModifiedOn");
                    var createdBy = o.Value<string>("CreatedBy");
                    var createdOn = o.Value<string>("CreatedOn");
                    var assignedTo = o.Value<string>("AssignedTo");
                    var assignedOn = o.Value<string>("AssignedOn");
                    var versions = JsonConvert.DeserializeObject<Contracts.Version[]>(o.Value<JArray>("Versions").ToString());

                    var dateTimeFormat = WexflowServer.Config["DateTimeFormat"];

                    var record = new Core.Db.Record
                    {
                        Name = name,
                        Description = description,
                        StartDate = string.IsNullOrEmpty(startDate) ? null : (DateTime?)DateTime.ParseExact(startDate, "dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                        EndDate = string.IsNullOrEmpty(endDate) ? null : (DateTime?)DateTime.ParseExact(endDate, "dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                        Comments = comments,
                        Approved = approved,
                        ManagerComments = managerComments,
                        ModifiedBy = !string.IsNullOrEmpty(modifiedBy) ? WexflowServer.WexflowEngine.GetUser(modifiedBy).GetDbId() : null,
                        ModifiedOn = string.IsNullOrEmpty(modifiedOn) ? null : (DateTime?)DateTime.ParseExact(modifiedOn, dateTimeFormat, CultureInfo.InvariantCulture),
                        CreatedBy = !string.IsNullOrEmpty(createdBy) ? WexflowServer.WexflowEngine.GetUser(createdBy).GetDbId() : null,
                        CreatedOn = !string.IsNullOrEmpty(createdOn) ? DateTime.ParseExact(createdOn, dateTimeFormat, CultureInfo.InvariantCulture) : DateTime.MinValue,
                        AssignedTo = !string.IsNullOrEmpty(assignedTo) ? WexflowServer.WexflowEngine.GetUser(assignedTo).GetDbId() : null,
                        AssignedOn = string.IsNullOrEmpty(assignedOn) ? null : (DateTime?)DateTime.ParseExact(assignedOn, dateTimeFormat, CultureInfo.InvariantCulture)
                    };

                    var recordVersions = new List<Core.Db.Version>();
                    foreach (var version in versions)
                    {
                        recordVersions.Add(new Core.Db.Version
                        {
                            RecordId = version.RecordId,
                            FilePath = version.FilePath
                        });
                    }

                    var recordId = WexflowServer.WexflowEngine.SaveRecord(id, record, recordVersions);
                    var res = recordId != "-1";

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Deletes records.
        /// </summary>
        private void DeleteRecords()
        {
            Post(GetPattern("delete-records"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var recordIds = JsonConvert.DeserializeObject<string[]>(JArray.Parse(json).ToString());
                    var res = WexflowServer.WexflowEngine.DeleteRecords(recordIds);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Searches for records by keyword.
        /// </summary>
        private void SearchRecords()
        {
            Get(GetPattern("search-records"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["s"].ToString();
                var recordsArray = WexflowServer.WexflowEngine.GetRecords(keyword);
                var recordsList = new List<Contracts.Record>();
                foreach (var record in recordsArray)
                {
                    Core.Db.User createdBy = !string.IsNullOrEmpty(record.CreatedBy) ? WexflowServer.WexflowEngine.GetUserById(record.CreatedBy) : null;
                    Core.Db.User modifiedBy = !string.IsNullOrEmpty(record.ModifiedBy) ? WexflowServer.WexflowEngine.GetUserById(record.ModifiedBy) : null;
                    Core.Db.User assignedTo = !string.IsNullOrEmpty(record.AssignedTo) ? WexflowServer.WexflowEngine.GetUserById(record.AssignedTo) : null;
                    var r = new Contracts.Record
                    {
                        Id = record.GetDbId(),
                        Name = record.Name,
                        Description = record.Description,
                        StartDate = record.StartDate != null ? record.StartDate.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        EndDate = record.EndDate != null ? record.EndDate.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        Comments = record.Comments,
                        Approved = record.Approved,
                        ManagerComments = record.ManagerComments,
                        ModifiedBy = modifiedBy != null ? modifiedBy.Username : string.Empty,
                        ModifiedOn = record.ModifiedOn != null ? record.ModifiedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        CreatedBy = createdBy != null ? createdBy.Username : string.Empty,
                        CreatedOn = record.CreatedOn.ToString(WexflowServer.Config["DateTimeFormat"]),
                        AssignedTo = assignedTo != null ? assignedTo.Username : string.Empty,
                        AssignedOn = record.AssignedOn != null ? record.AssignedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty
                    };

                    Core.Db.Approver[] approvers = WexflowServer.WexflowEngine.GetApprovers(record.GetDbId());
                    var approversList = new List<Contracts.Approver>();
                    foreach (var approver in approvers)
                    {
                        var approverUser = WexflowServer.WexflowEngine.GetUserById(approver.UserId);
                        if (approverUser != null)
                        {
                            var a = new Contracts.Approver
                            {
                                ApprovedBy = approverUser.Username,
                                Approved = approver.Approved,
                                ApprovedOn = approver.ApprovedOn == null ? string.Empty : approver.ApprovedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"])
                            };
                            approversList.Add(a);
                        }
                    }
                    r.Approvers = approversList.ToArray();

                    dynamic versions = WexflowServer.WexflowEngine.GetVersions(record.GetDbId());
                    var versionsList = new List<Contracts.Version>();
                    foreach (var version in versions)
                    {
                        var v = new Contracts.Version
                        {
                            Id = version.GetDbId(),
                            RecordId = version.RecordId,
                            FilePath = version.FilePath,
                            FileName = Path.GetFileName(version.FilePath),
                            CreatedOn = version.CreatedOn.ToString(WexflowServer.Config["DateTimeFormat"]),
                            FileSize = GetFileSize(version.FilePath)
                        };
                        versionsList.Add(v);
                    }
                    r.Versions = versionsList.ToArray();
                    recordsList.Add(r);
                }

                var recordsStr = JsonConvert.SerializeObject(recordsList.ToArray());
                var recordsBytes = Encoding.UTF8.GetBytes(recordsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(recordsBytes, 0, recordsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Retrieves records created by a user.
        /// </summary>
        private void GetRecordsCreatedBy()
        {
            Get(GetPattern("records-created-by"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string createdByUsername = Request.Query["c"].ToString();
                Core.Db.User createdBy = WexflowServer.WexflowEngine.GetUser(createdByUsername);
                if (createdBy == null)
                {
                    var emptyBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(Array.Empty<Contracts.Record>()));
                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(emptyBytes, 0, emptyBytes.Length)
                    };
                }

                var recordsArray = WexflowServer.WexflowEngine.GetRecordsCreatedBy(createdBy.GetDbId());
                var recordsList = new List<Contracts.Record>();
                foreach (var record in recordsArray)
                {
                    var createdByUser = !string.IsNullOrEmpty(record.CreatedBy) ? WexflowServer.WexflowEngine.GetUserById(record.CreatedBy) : null;
                    var modifiedByUser = !string.IsNullOrEmpty(record.ModifiedBy) ? WexflowServer.WexflowEngine.GetUserById(record.ModifiedBy) : null;
                    var assignedToUser = !string.IsNullOrEmpty(record.AssignedTo) ? WexflowServer.WexflowEngine.GetUserById(record.AssignedTo) : null;
                    var r = new Contracts.Record
                    {
                        Id = record.GetDbId(),
                        Name = record.Name,
                        Description = record.Description,
                        StartDate = record.StartDate.HasValue ? record.StartDate.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        EndDate = record.EndDate.HasValue ? record.EndDate.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        Comments = record.Comments,
                        Approved = record.Approved,
                        ManagerComments = record.ManagerComments,
                        ModifiedBy = modifiedByUser != null ? modifiedByUser.Username : string.Empty,
                        ModifiedOn = record.ModifiedOn.HasValue ? record.ModifiedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        CreatedBy = createdByUser != null ? createdByUser.Username : string.Empty,
                        CreatedOn = record.CreatedOn.ToString(WexflowServer.Config["DateTimeFormat"]),
                        AssignedTo = assignedToUser != null ? assignedToUser.Username : string.Empty,
                        AssignedOn = record.AssignedOn.HasValue ? record.AssignedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty
                    };

                    var approvers = WexflowServer.WexflowEngine.GetApprovers(record.GetDbId());
                    var approversList = new List<Contracts.Approver>();
                    foreach (var approver in approvers)
                    {
                        var approverUser = WexflowServer.WexflowEngine.GetUserById(approver.UserId);
                        if (approverUser != null)
                        {
                            var a = new Contracts.Approver
                            {
                                ApprovedBy = approverUser.Username,
                                Approved = approver.Approved,
                                ApprovedOn = approver.ApprovedOn == null ? string.Empty : approver.ApprovedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"])
                            };
                            approversList.Add(a);
                        }
                    }
                    r.Approvers = approversList.ToArray();

                    var versions = WexflowServer.WexflowEngine.GetVersions(record.GetDbId());
                    var versionsList = new List<Contracts.Version>();
                    foreach (var version in versions)
                    {
                        var v = new Contracts.Version
                        {
                            Id = version.GetDbId(),
                            RecordId = version.RecordId,
                            FilePath = version.FilePath,
                            FileName = Path.GetFileName(version.FilePath),
                            CreatedOn = version.CreatedOn.ToString(WexflowServer.Config["DateTimeFormat"]),
                            FileSize = GetFileSize(version.FilePath)
                        };
                        versionsList.Add(v);
                    }
                    r.Versions = versionsList.ToArray();
                    recordsList.Add(r);
                }

                var recordsStr = JsonConvert.SerializeObject(recordsList.ToArray());
                var recordsBytes = Encoding.UTF8.GetBytes(recordsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(recordsBytes, 0, recordsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Searches for records assigned to or created by a user by keyword.
        /// </summary>
        private void SearchRecordsCreatedByOrAssignedTo()
        {
            Get(GetPattern("search-records-created-by-or-assigned-to"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string keyword = Request.Query["s"].ToString();
                string createdByUsername = Request.Query["c"].ToString();
                Core.Db.User createdBy = !string.IsNullOrEmpty(createdByUsername) ? WexflowServer.WexflowEngine.GetUser(createdByUsername) : null;
                string assignedToUsername = Request.Query["a"].ToString();
                Core.Db.User assignedTo = !string.IsNullOrEmpty(assignedToUsername) ? WexflowServer.WexflowEngine.GetUser(assignedToUsername) : null;

                var recordsArray = WexflowServer.WexflowEngine.GetRecordsCreatedByOrAssignedTo(createdBy != null ? createdBy.GetDbId() : string.Empty, assignedTo != null ? assignedTo.GetDbId() : string.Empty, keyword);
                var recordsList = new List<Contracts.Record>();
                foreach (var record in recordsArray)
                {
                    Core.Db.User createdByUser = !string.IsNullOrEmpty(record.CreatedBy) ? WexflowServer.WexflowEngine.GetUserById(record.CreatedBy) : null;
                    Core.Db.User modifiedByUser = !string.IsNullOrEmpty(record.ModifiedBy) ? WexflowServer.WexflowEngine.GetUserById(record.ModifiedBy) : null;
                    Core.Db.User assignedToUser = !string.IsNullOrEmpty(record.AssignedTo) ? WexflowServer.WexflowEngine.GetUserById(record.AssignedTo) : null;
                    var r = new Contracts.Record
                    {
                        Id = record.GetDbId(),
                        Name = record.Name,
                        Description = record.Description,
                        StartDate = record.StartDate != null ? record.StartDate.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        EndDate = record.EndDate != null ? record.EndDate.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        Comments = record.Comments,
                        Approved = record.Approved,
                        ManagerComments = record.ManagerComments,
                        ModifiedBy = modifiedByUser != null ? modifiedByUser.Username : string.Empty,
                        ModifiedOn = record.ModifiedOn != null ? record.ModifiedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty,
                        CreatedBy = createdByUser != null ? createdByUser.Username : string.Empty,
                        CreatedOn = record.CreatedOn.ToString(WexflowServer.Config["DateTimeFormat"]),
                        AssignedTo = assignedToUser != null ? assignedToUser.Username : string.Empty,
                        AssignedOn = record.AssignedOn != null ? record.AssignedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"]) : string.Empty
                    };

                    Core.Db.Approver[] approvers = WexflowServer.WexflowEngine.GetApprovers(record.GetDbId());
                    var approversList = new List<Contracts.Approver>();
                    foreach (var approver in approvers)
                    {
                        var approverUser = WexflowServer.WexflowEngine.GetUserById(approver.UserId);
                        if (approverUser != null)
                        {
                            var a = new Contracts.Approver
                            {
                                ApprovedBy = approverUser.Username,
                                Approved = approver.Approved,
                                ApprovedOn = approver.ApprovedOn == null ? string.Empty : approver.ApprovedOn.Value.ToString(WexflowServer.Config["DateTimeFormat"])
                            };
                            approversList.Add(a);
                        }
                    }
                    r.Approvers = approversList.ToArray();

                    dynamic versions = WexflowServer.WexflowEngine.GetVersions(record.GetDbId());
                    var versionsList = new List<Contracts.Version>();
                    foreach (var version in versions)
                    {
                        var v = new Contracts.Version
                        {
                            Id = version.GetDbId(),
                            RecordId = version.RecordId,
                            FilePath = version.FilePath,
                            FileName = Path.GetFileName(version.FilePath),
                            CreatedOn = version.CreatedOn.ToString(WexflowServer.Config["DateTimeFormat"]),
                            FileSize = GetFileSize(version.FilePath)
                        };
                        versionsList.Add(v);
                    }
                    r.Versions = versionsList.ToArray();
                    recordsList.Add(r);
                }

                var recordsStr = JsonConvert.SerializeObject(recordsList.ToArray());
                var recordsBytes = Encoding.UTF8.GetBytes(recordsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(recordsBytes, 0, recordsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Indicates whether the user has notifications or not.
        /// </summary>
        private void HasNotifications()
        {
            Get(GetPattern("has-notifications"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (user == null)
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string assignedToUsername = Request.Query["a"].ToString();
                Core.Db.User assignedTo = WexflowServer.WexflowEngine.GetUser(assignedToUsername);
                var res = assignedTo != null && WexflowServer.WexflowEngine.HasNotifications(assignedTo.GetDbId());

                var resStr = JsonConvert.SerializeObject(res);
                var resBytes = Encoding.UTF8.GetBytes(resStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(resBytes, 0, resBytes.Length)
                };
            });
        }

        /// <summary>
        /// Marks notifications as read.
        /// </summary>
        private void MarkNotificationsAsRead()
        {
            Post(GetPattern("mark-notifications-as-read"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var notificationIds = JsonConvert.DeserializeObject<string[]>(JArray.Parse(json).ToString());
                    var res = WexflowServer.WexflowEngine.MarkNotificationsAsRead(notificationIds);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Marks notifications as unread.
        /// </summary>
        private void MarkNotificationsAsUnread()
        {
            Post(GetPattern("mark-notifications-as-unread"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var notificationIds = JsonConvert.DeserializeObject<string[]>(JArray.Parse(json).ToString());
                    var res = WexflowServer.WexflowEngine.MarkNotificationsAsUnread(notificationIds);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Deletes notifications.
        /// </summary>
        private void DeleteNotifications()
        {
            Post(GetPattern("delete-notifications"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var json = RequestStream.FromStream(Request.Body).AsString();
                    var notificationIds = JsonConvert.DeserializeObject<string[]>(JArray.Parse(json).ToString());
                    var res = WexflowServer.WexflowEngine.DeleteNotifications(notificationIds);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Searches for notifications of a user.
        /// </summary>
        private void SearchNotifications()
        {
            Get(GetPattern("search-notifications"), args =>
            {
                var user = GetAuthenticatedUser(Context);
                if (!IsAdmin(user))
                {
                    return Nancy.HttpStatusCode.Unauthorized;
                }

                string assignedToUsername = Request.Query["a"].ToString();
                Core.Db.User assignedTo = WexflowServer.WexflowEngine.GetUser(assignedToUsername);
                string keyword = Request.Query["s"].ToString();

                var notifications = Array.Empty<Contracts.Notification>();
                if (assignedTo != null)
                {
                    dynamic notificationsArray = WexflowServer.WexflowEngine.GetNotifications(assignedTo.GetDbId(), keyword);
                    var notificationList = new List<Contracts.Notification>();
                    foreach (var notification in notificationsArray)
                    {
                        Core.Db.User assignedByUser = !string.IsNullOrEmpty(notification.AssignedBy) ? WexflowServer.WexflowEngine.GetUserById(notification.AssignedBy) : null;
                        Core.Db.User assignedToUser = !string.IsNullOrEmpty(notification.AssignedTo) ? WexflowServer.WexflowEngine.GetUserById(notification.AssignedTo) : null;
                        var n = new Contracts.Notification
                        {
                            Id = notification.GetDbId(),
                            AssignedBy = assignedByUser != null ? assignedByUser.Username : string.Empty,
                            AssignedOn = notification.AssignedOn.ToString(WexflowServer.Config["DateTimeFormat"]),
                            AssignedTo = assignedToUser != null ? assignedToUser.Username : string.Empty,
                            Message = notification.Message,
                            IsRead = notification.IsRead
                        };
                        notificationList.Add(n);
                    }
                    notifications = notificationList.ToArray();
                }

                var notificationsStr = JsonConvert.SerializeObject(notifications);
                var notificationsBytes = Encoding.UTF8.GetBytes(notificationsStr);

                return new Response
                {
                    ContentType = "application/json",
                    Contents = s => s.Write(notificationsBytes, 0, notificationsBytes.Length)
                };
            });
        }

        /// <summary>
        /// Notifies a user.
        /// </summary>
        private bool NotifyUser(Core.Db.User assignedBy, Core.Db.User assignedTo, string message)
        {
            var res = false;
            if (assignedTo != null && !string.IsNullOrEmpty(message))
            {
                var notification = new Core.Db.Notification
                {
                    AssignedBy = assignedBy.GetDbId(),
                    AssignedOn = DateTime.Now,
                    AssignedTo = assignedTo.GetDbId(),
                    Message = message,
                    IsRead = false
                };
                var id = WexflowServer.WexflowEngine.InsertNotification(notification);
                res = id != "-1";

                var enableEmailNotifications = bool.Parse(WexflowServer.Config["EnableEmailNotifications"]);
                if (enableEmailNotifications)
                {
                    var subject = $"Wexflow notification from {assignedBy.Username}";
                    var body = message;

                    var host = WexflowServer.Config["Smtp.Host"];
                    var port = int.Parse(WexflowServer.Config["Smtp.Port"]);
                    var enableSsl = bool.Parse(WexflowServer.Config["Smtp.EnableSsl"]);
                    var smtpUser = WexflowServer.Config["Smtp.User"];
                    var smtpPassword = WexflowServer.Config["Smtp.Password"];
                    var from = WexflowServer.Config["Smtp.From"];

                    Send(host, port, enableSsl, smtpUser, smtpPassword, assignedTo.Email, from, subject, body);
                }
            }
            return res;
        }

        /// <summary>
        /// Notifies a user.
        /// </summary>
        private void Notify()
        {
            Post(GetPattern("notify"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    string assignedToUsername = Request.Query["a"].ToString();
                    string message = Request.Query["m"].ToString();
                    var assignedTo = WexflowServer.WexflowEngine.GetUser(assignedToUsername);
                    var res = NotifyUser(user, assignedTo, message);

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }

        /// <summary>
        /// Notifies approvers.
        /// </summary>
        private void NotifyApprovers()
        {
            Post(GetPattern("notify-approvers"), args =>
            {
                try
                {
                    var user = GetAuthenticatedUser(Context);
                    if (!IsAdmin(user))
                    {
                        return Nancy.HttpStatusCode.Unauthorized;
                    }

                    var res = true;
                    string recordId = Request.Query["r"].ToString();
                    string message = Request.Query["m"].ToString();

                    var approvers = WexflowServer.WexflowEngine.GetApprovers(recordId);
                    foreach (var approver in approvers)
                    {
                        var approverUser = WexflowServer.WexflowEngine.GetUserById(approver.UserId);
                        res &= NotifyUser(user, approverUser, message);
                    }

                    var resStr = JsonConvert.SerializeObject(res);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
                catch (Exception e)
                {
                    Console.WriteLine(e);

                    var resStr = JsonConvert.SerializeObject(false);
                    var resBytes = Encoding.UTF8.GetBytes(resStr);

                    return new Response
                    {
                        ContentType = "application/json",
                        Contents = s => s.Write(resBytes, 0, resBytes.Length)
                    };
                }
            });
        }
    }
}
