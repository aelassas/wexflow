using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using Wexflow.Core.Db;
using SQLiteApprover = Wexflow.Core.Db.SQLite.Approver;
using SQLiteDb = Wexflow.Core.Db.SQLite.Db;
using SQLiteEntry = Wexflow.Core.Db.SQLite.Entry;
using SQLiteHistoryEntry = Wexflow.Core.Db.SQLite.HistoryEntry;
using SQLiteNotification = Wexflow.Core.Db.SQLite.Notification;
using SQLiteRecord = Wexflow.Core.Db.SQLite.Record;
using SQLiteUser = Wexflow.Core.Db.SQLite.User;
using SQLiteUserWorkflow = Wexflow.Core.Db.SQLite.UserWorkflow;
using SQLiteVersion = Wexflow.Core.Db.SQLite.Version;
using SQLiteWorkflow = Wexflow.Core.Db.SQLite.Workflow;

namespace Wexflow.NetCore.Tests.Db
{
    [TestClass]
    public class SQLite
    {
        private string _dbPath;
        private string _connectionString;
        private SQLiteDb _db;

        [TestInitialize]
        public void Setup()
        {
            _dbPath = Path.Combine(Path.GetTempPath(), string.Format("wexflow_sqlite_test_{0:N}.db", System.Guid.NewGuid()));
            _connectionString = string.Format("Data Source={0};Version=3;", _dbPath);
            _db = new SQLiteDb(_connectionString);
            _db.Init();
        }

        [TestCleanup]
        public void Cleanup()
        {
            if (_db != null)
            {
                _db.Dispose();
            }

            SQLiteConnection.ClearAllPools();

            if (File.Exists(_dbPath))
            {
                try
                {
                    File.Delete(_dbPath);
                }
                catch
                {
                    // Best-effort cleanup on Windows if handle release is delayed.
                }
            }
        }

        private static void AssertThrows<TException>(Action action) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException)
            {
                return;
            }

            Assert.Fail(string.Format("Expected exception of type {0} was not thrown.", typeof(TException).FullName));
        }

        #region Init & StatusCount

        [TestMethod]
        public void Init_CreatesDefaultAdminAndResetsStatusCounts()
        {
            var admin = _db.GetUser("admin");
            Assert.IsNotNull(admin);
            Assert.AreEqual("admin", admin.Username);

            var statusCount = _db.GetStatusCount();
            Assert.IsNotNull(statusCount);
            Assert.AreEqual(0, statusCount.PendingCount);
            Assert.AreEqual(0, statusCount.RunningCount);
            Assert.AreEqual(0, statusCount.DoneCount);
            Assert.AreEqual(0, statusCount.FailedCount);
            Assert.AreEqual(0, statusCount.WarningCount);
            Assert.AreEqual(0, statusCount.DisabledCount);
            Assert.AreEqual(0, statusCount.StoppedCount);
            Assert.AreEqual(0, statusCount.RejectedCount);
        }

        [TestMethod]
        public void Init_UpgradesLegacyMd5AdminPasswordToPbkdf2()
        {
            const string legacyMd5 = "e10adc3949ba59abbe56e057f20f883e";

            using (var conn = new SQLiteConnection(_connectionString))
            {
                conn.Open();
                using (var cmd = new SQLiteCommand(
                    "UPDATE " + Core.Db.User.DOCUMENT_NAME
                    + " SET " + SQLiteUser.COLUMN_NAME_PASSWORD + " = @pwd"
                    + " WHERE " + SQLiteUser.COLUMN_NAME_USERNAME + " = 'admin';",
                    conn))
                {
                    cmd.Parameters.AddWithValue("@pwd", legacyMd5);
                    cmd.ExecuteNonQuery();
                }
            }

            _db.Init();

            var updatedPwd = _db.GetPassword("admin");
            Assert.IsNotNull(updatedPwd);
            Assert.AreNotEqual(legacyMd5, updatedPwd);
            Assert.AreNotEqual(32, updatedPwd.Length);
        }

        [TestMethod]
        public void Init_UpgradesLegacySha256AdminPasswordToPbkdf2()
        {
            const string legacySha256 = "8d969eef6ecad3c29a3a629280e686cf0c3f5d5a86aff3ca12020c923adc6c92";

            using (var conn = new SQLiteConnection(_connectionString))
            {
                conn.Open();
                using (var cmd = new SQLiteCommand(
                    "UPDATE " + Core.Db.User.DOCUMENT_NAME
                    + " SET " + SQLiteUser.COLUMN_NAME_PASSWORD + " = @pwd"
                    + " WHERE " + SQLiteUser.COLUMN_NAME_USERNAME + " = 'admin';",
                    conn))
                {
                    cmd.Parameters.AddWithValue("@pwd", legacySha256);
                    cmd.ExecuteNonQuery();
                }
            }

            _db.Init();

            var updatedPwd = _db.GetPassword("admin");
            Assert.IsNotNull(updatedPwd);
            Assert.AreNotEqual(legacySha256, updatedPwd);
            Assert.AreNotEqual(64, updatedPwd.Length);
        }

        [TestMethod]
        public void StatusCount_IncrementDecrementAndClear()
        {
            _db.IncrementPendingCount();
            _db.IncrementPendingCount();
            _db.DecrementPendingCount();

            _db.IncrementRunningCount();
            _db.IncrementRunningCount();
            _db.DecrementRunningCount();

            _db.IncrementDoneCount();
            _db.IncrementFailedCount();
            _db.IncrementWarningCount();
            _db.IncrementDisabledCount();
            _db.IncrementStoppedCount();
            _db.IncrementRejectedCount();

            var sc = _db.GetStatusCount();
            Assert.IsNotNull(sc);
            Assert.AreEqual(1, sc.PendingCount);
            Assert.AreEqual(1, sc.RunningCount);
            Assert.AreEqual(1, sc.DoneCount);
            Assert.AreEqual(1, sc.FailedCount);
            Assert.AreEqual(1, sc.WarningCount);
            Assert.AreEqual(1, sc.DisabledCount);
            Assert.AreEqual(1, sc.StoppedCount);
            Assert.AreEqual(1, sc.RejectedCount);

            _db.ClearStatusCount();
            Assert.IsNull(_db.GetStatusCount());
        }

        #endregion

        #region Users

        [TestMethod]
        public void Users_CrudAndQueries()
        {
            var user = new SQLiteUser
            {
                Username = "alice",
                Password = "hash-password-1",
                Email = "alice@example.com",
                UserProfile = UserProfile.Administrator,
                CreatedOn = DateTime.Now,
                ModifiedOn = DateTime.MinValue
            };

            _db.InsertUser(user);

            var fetched = _db.GetUser("alice");
            Assert.IsNotNull(fetched);
            Assert.AreEqual("alice", fetched.Username);
            Assert.AreEqual("alice@example.com", fetched.Email);
            Assert.AreEqual(UserProfile.Administrator, fetched.UserProfile);
            Assert.AreEqual("hash-password-1", _db.GetPassword("alice"));

            var byId = _db.GetUserById(fetched.GetDbId());
            Assert.IsNotNull(byId);
            Assert.AreEqual(fetched.Username, byId.Username);

            _db.UpdatePassword("alice", "hash-password-2");
            Assert.AreEqual("hash-password-2", _db.GetPassword("alice"));

            _db.UpdateUsernameAndEmailAndUserProfile(
                fetched.GetDbId(),
                "alice_updated",
                "alice.updated@example.com",
                UserProfile.Restricted);

            var updated = _db.GetUserById(fetched.GetDbId());
            Assert.AreEqual("alice_updated", updated.Username);
            Assert.AreEqual("alice.updated@example.com", updated.Email);
            Assert.AreEqual(UserProfile.Restricted, updated.UserProfile);

            updated.UserProfile = UserProfile.Administrator;
            updated.Email = "alice.final@example.com";
            updated.Password = "hash-password-3";
            _db.UpdateUser(updated.GetDbId(), updated);

            var adminsAsc = _db.GetAdministrators("alice", UserOrderBy.UsernameAscending).ToList();
            Assert.AreEqual(1, adminsAsc.Count);
            Assert.AreEqual("alice.final@example.com", adminsAsc[0].Email);

            var adminsDesc = _db.GetAdministrators("alice", UserOrderBy.UsernameDescending).ToList();
            Assert.AreEqual(1, adminsDesc.Count);

            var allUsersByKeyword = _db.GetUsers("alice", UserOrderBy.UsernameDescending).ToList();
            Assert.AreEqual(1, allUsersByKeyword.Count);
            Assert.IsTrue(_db.GetUsers().Count() >= 2);

            var nonRestricted = _db.GetNonRestricedUsers().ToList();
            Assert.IsTrue(nonRestricted.Any(u => u.Username == "alice_updated"));

            _db.DeleteUser("alice_updated", "hash-password-3");
            Assert.IsNull(_db.GetUser("alice_updated"));
            Assert.IsNull(_db.GetPassword("alice_updated"));
        }

        #endregion

        #region Workflows & UserWorkflows

        [TestMethod]
        public void WorkflowsAndUserWorkflows_CrudAndRelations()
        {
            var user = new SQLiteUser
            {
                Username = "wfuser",
                Password = "pwd",
                Email = "wfuser@example.com",
                UserProfile = UserProfile.Restricted,
                CreatedOn = DateTime.Now,
                ModifiedOn = DateTime.MinValue
            };
            _db.InsertUser(user);
            var userId = _db.GetUser("wfuser").GetDbId();

            var wf1Id = _db.InsertWorkflow(new SQLiteWorkflow { Xml = "<Workflow id='1'><Name>One</Name></Workflow>" });
            var wf2Id = _db.InsertWorkflow(new SQLiteWorkflow { Xml = "<Workflow id='2'><Name>Two</Name></Workflow>" });
            var wf3Id = _db.InsertWorkflow(new SQLiteWorkflow { Xml = "<Workflow id='3'><Name>Three</Name></Workflow>" });

            var wf1 = _db.GetWorkflow(wf1Id);
            Assert.IsNotNull(wf1);
            StringAssert.Contains(wf1.Xml, "One");

            _db.UpdateWorkflow(wf1Id, new SQLiteWorkflow { Xml = "<Workflow id='1'><Name>OneUpdated</Name></Workflow>" });
            StringAssert.Contains(_db.GetWorkflow(wf1Id).Xml, "OneUpdated");

            Assert.AreEqual(3, _db.GetWorkflows().Count());

            _db.InsertUserWorkflowRelation(new SQLiteUserWorkflow { UserId = userId, WorkflowId = wf1Id });
            _db.InsertUserWorkflowRelation(new SQLiteUserWorkflow { UserId = userId, WorkflowId = wf2Id });

            Assert.IsTrue(_db.CheckUserWorkflow(userId, wf1Id));
            Assert.IsTrue(_db.CheckUserWorkflow(userId, wf2Id));
            Assert.IsFalse(_db.CheckUserWorkflow(userId, wf3Id));
            Assert.AreEqual(2, _db.GetUserWorkflows(userId).Count());

            _db.DeleteUserWorkflowRelationsByWorkflowId(wf1Id);
            Assert.IsFalse(_db.CheckUserWorkflow(userId, wf1Id));

            _db.DeleteUserWorkflowRelationsByUserId(userId);
            Assert.AreEqual(0, _db.GetUserWorkflows(userId).Count());

            _db.DeleteWorkflow(wf1Id);
            Assert.IsNull(_db.GetWorkflow(wf1Id));

            _db.DeleteWorkflows(new[] { wf2Id, wf3Id });
            Assert.AreEqual(0, _db.GetWorkflows().Count());
        }

        #endregion

        #region Entries

        [TestMethod]
        public void Entries_CrudFilterPagingAndOrder()
        {
            var job1 = System.Guid.NewGuid();
            var job2 = System.Guid.NewGuid();
            var baseTime = new DateTime(2027, 1, 15, 10, 0, 0, 123);

            _db.InsertEntry(new SQLiteEntry
            {
                Name = "Alpha Job",
                Description = "First description",
                LaunchType = LaunchType.Startup,
                Status = Status.Pending,
                StatusDate = baseTime,
                WorkflowId = 10,
                JobId = job1.ToString(),
                Logs = "log-1"
            });

            _db.InsertEntry(new SQLiteEntry
            {
                Name = "Beta Job",
                Description = "Second description",
                LaunchType = LaunchType.Trigger,
                Status = Status.Done,
                StatusDate = baseTime.AddMilliseconds(500),
                WorkflowId = 20,
                JobId = job2.ToString(),
                Logs = "log-2"
            });

            var all = _db.GetEntries().ToList();
            Assert.AreEqual(2, all.Count);

            var byWf = _db.GetEntry(10);
            Assert.IsNotNull(byWf);
            Assert.AreEqual("Alpha Job", byWf.Name);
            Assert.AreEqual("log-1", _db.GetEntryLogs(byWf.GetDbId()));

            var byWfAndJob = _db.GetEntry(20, job2);
            Assert.IsNotNull(byWfAndJob);
            Assert.AreEqual("Beta Job", byWfAndJob.Name);

            byWf.Status = Status.Failed;
            byWf.Logs = "log-1-updated";
            _db.UpdateEntry(byWf.GetDbId(), byWf);
            Assert.AreEqual(Status.Failed, _db.GetEntry(10).Status);
            Assert.AreEqual("log-1-updated", _db.GetEntryLogs(byWf.GetDbId()));

            var minDate = _db.GetEntryStatusDateMin();
            var maxDate = _db.GetEntryStatusDateMax();
            Assert.AreEqual(baseTime, minDate);
            Assert.AreEqual(baseTime.AddMilliseconds(500), maxDate);

            Assert.AreEqual(2, _db.GetEntriesCount("job", baseTime.AddSeconds(-1), baseTime.AddSeconds(1)));
            Assert.AreEqual(1, _db.GetEntriesCount("alpha", baseTime.AddSeconds(-1), baseTime.AddSeconds(1)));

            var page1 = _db.GetEntries("job", baseTime.AddSeconds(-1), baseTime.AddSeconds(1), 1, 1, EntryOrderBy.StatusDateDescending).ToList();
            Assert.AreEqual(1, page1.Count);
            Assert.AreEqual("Beta Job", page1[0].Name);

            var page2 = _db.GetEntries("job", baseTime.AddSeconds(-1), baseTime.AddSeconds(1), 2, 1, EntryOrderBy.StatusDateDescending).ToList();
            Assert.AreEqual(1, page2.Count);
            Assert.AreEqual("Alpha Job", page2[0].Name);

            _db.ClearEntries();
            Assert.AreEqual(0, _db.GetEntries().Count());
        }

        [TestMethod]
        public void Entries_EmptyTable_MinMaxDateDoesNotThrow()
        {
            var min = _db.GetEntryStatusDateMin();
            var max = _db.GetEntryStatusDateMax();

            Assert.IsTrue(min > DateTime.MinValue);
            Assert.IsTrue(max > DateTime.MinValue);
        }

        #endregion

        #region HistoryEntries

        [TestMethod]
        public void HistoryEntries_CrudFilterPagingAndOrder()
        {
            var baseTime = new DateTime(2027, 2, 1, 12, 30, 0, 250);

            _db.InsertHistoryEntry(new SQLiteHistoryEntry
            {
                Name = "Hist One",
                Description = "Desc A",
                LaunchType = LaunchType.Periodic,
                Status = Status.Done,
                StatusDate = baseTime,
                WorkflowId = 1,
                Logs = "hist-log-1"
            });

            _db.InsertHistoryEntry(new SQLiteHistoryEntry
            {
                Name = "Hist Two",
                Description = "Desc B",
                LaunchType = LaunchType.Cron,
                Status = Status.Warning,
                StatusDate = baseTime.AddMinutes(5),
                WorkflowId = 2,
                Logs = "hist-log-2"
            });

            var all = _db.GetHistoryEntries().ToList();
            Assert.AreEqual(2, all.Count);
            Assert.AreEqual("hist-log-1", _db.GetHistoryEntryLogs(all[0].GetDbId()));

            Assert.AreEqual(2, _db.GetHistoryEntries("hist").Count());
            Assert.AreEqual(1, _db.GetHistoryEntries("hist", 1, 1).Count());
            Assert.AreEqual(2, _db.GetHistoryEntriesCount("hist"));
            Assert.AreEqual(1, _db.GetHistoryEntriesCount("desc b", baseTime.AddMinutes(-1), baseTime.AddMinutes(10)));

            var ordered = _db.GetHistoryEntries("hist", baseTime.AddMinutes(-1), baseTime.AddMinutes(10), 1, 10, EntryOrderBy.NameDescending).ToList();
            Assert.AreEqual(2, ordered.Count);
            Assert.AreEqual("Hist Two", ordered[0].Name);
            Assert.AreEqual("Hist One", ordered[1].Name);

            Assert.AreEqual(baseTime, _db.GetHistoryEntryStatusDateMin());
            Assert.AreEqual(baseTime.AddMinutes(5), _db.GetHistoryEntryStatusDateMax());
        }

        [TestMethod]
        public void HistoryEntries_EmptyTable_MinMaxDateDoesNotThrow()
        {
            var min = _db.GetHistoryEntryStatusDateMin();
            var max = _db.GetHistoryEntryStatusDateMax();

            Assert.IsTrue(min > DateTime.MinValue);
            Assert.IsTrue(max > DateTime.MinValue);
        }

        #endregion

        #region Records, Versions, Notifications, Approvers

        [TestMethod]
        public void RecordsVersionsNotificationsApprovers_FullLifecycle()
        {
            var adminId = _db.GetUser("admin").GetDbId();

            _db.InsertUser(new SQLiteUser
            {
                Username = "reviewer",
                Password = "pwd",
                Email = "reviewer@example.com",
                UserProfile = UserProfile.Administrator,
                CreatedOn = DateTime.Now,
                ModifiedOn = DateTime.MinValue
            });
            var reviewerId = _db.GetUser("reviewer").GetDbId();

            // Records
            var recordId = _db.InsertRecord(new SQLiteRecord
            {
                Name = "Invoice #101",
                Description = "Monthly invoice",
                Approved = false,
                StartDate = new DateTime(2027, 1, 1, 8, 0, 0, 0),
                EndDate = null,
                Comments = "Initial",
                ManagerComments = "Pending",
                CreatedBy = adminId,
                ModifiedBy = string.Empty,
                ModifiedOn = null,
                AssignedTo = reviewerId,
                AssignedOn = new DateTime(2027, 1, 1, 9, 0, 0, 0)
            });

            var record = _db.GetRecord(recordId);
            Assert.IsNotNull(record);
            Assert.AreEqual("Invoice #101", record.Name);
            Assert.IsFalse(record.Approved);
            Assert.IsNull(record.EndDate);

            record.Approved = true;
            record.ModifiedBy = reviewerId;
            record.EndDate = new DateTime(2027, 1, 2, 10, 0, 0, 0);
            _db.UpdateRecord(recordId, record);

            var updatedRecord = _db.GetRecord(recordId);
            Assert.IsTrue(updatedRecord.Approved);
            Assert.IsNotNull(updatedRecord.EndDate);

            Assert.AreEqual(1, _db.GetRecords("invoice").Count());
            Assert.AreEqual(1, _db.GetRecordsCreatedBy(adminId).Count());
            Assert.AreEqual(1, _db.GetRecordsCreatedByOrAssignedTo(adminId, reviewerId, "invoice").Count());

            // Versions
            var v1Id = _db.InsertVersion(new SQLiteVersion { RecordId = recordId, FilePath = "/tmp/v1.pdf" });
            System.Threading.Thread.Sleep(20);
            var v2Id = _db.InsertVersion(new SQLiteVersion { RecordId = recordId, FilePath = "/tmp/v2.pdf" });

            Assert.AreEqual(2, _db.GetVersions(recordId).Count());
            Assert.AreEqual("/tmp/v2.pdf", _db.GetLatestVersion(recordId).FilePath);

            _db.UpdateVersion(v2Id, new SQLiteVersion { RecordId = recordId, FilePath = "/tmp/v2-final.pdf" });
            Assert.AreEqual("/tmp/v2-final.pdf", _db.GetLatestVersion(recordId).FilePath);

            _db.DeleteVersions(new[] { v1Id, v2Id });
            Assert.AreEqual(0, _db.GetVersions(recordId).Count());

            // Notifications
            var n1Id = _db.InsertNotification(new SQLiteNotification
            {
                AssignedBy = adminId,
                AssignedTo = reviewerId,
                AssignedOn = DateTime.Now,
                Message = "Please review Invoice #101",
                IsRead = false
            });

            Assert.IsTrue(_db.HasNotifications(reviewerId));
            Assert.AreEqual(1, _db.GetNotifications(reviewerId, "invoice").Count());

            _db.MarkNotificationsAsRead(new[] { n1Id });
            Assert.IsFalse(_db.HasNotifications(reviewerId));

            _db.MarkNotificationsAsUnread(new[] { n1Id });
            Assert.IsTrue(_db.HasNotifications(reviewerId));

            _db.DeleteNotifications(new[] { n1Id });
            Assert.AreEqual(0, _db.GetNotifications(reviewerId, "invoice").Count());

            // Approvers
            var a1Id = _db.InsertApprover(new SQLiteApprover
            {
                UserId = adminId,
                RecordId = recordId,
                Approved = false,
                ApprovedOn = null
            });

            _db.InsertApprover(new SQLiteApprover
            {
                UserId = reviewerId,
                RecordId = recordId,
                Approved = true,
                ApprovedOn = DateTime.Now
            });

            Assert.AreEqual(2, _db.GetApprovers(recordId).Count());

            _db.DeleteApprovedApprovers(recordId);
            Assert.AreEqual(1, _db.GetApprovers(recordId).Count());

            _db.UpdateApprover(a1Id, new SQLiteApprover
            {
                UserId = adminId,
                RecordId = recordId,
                Approved = true,
                ApprovedOn = DateTime.Now
            });
            Assert.IsTrue(_db.GetApprovers(recordId).Single().Approved);

            _db.DeleteApproversByUserId(adminId);
            Assert.AreEqual(0, _db.GetApprovers(recordId).Count());

            _db.InsertApprover(new SQLiteApprover
            {
                UserId = reviewerId,
                RecordId = recordId,
                Approved = false,
                ApprovedOn = null
            });
            _db.DeleteApproversByRecordId(recordId);
            Assert.AreEqual(0, _db.GetApprovers(recordId).Count());

            // Delete record
            _db.DeleteRecords(new[] { recordId });
            Assert.IsNull(_db.GetRecord(recordId));
        }

        #endregion

        #region Regression Tests

        [TestMethod]
        public void Regression_DateTimeFormat_MillisecondBoundaryFiltering()
        {
            var exactFrom = new DateTime(2027, 6, 10, 14, 0, 0, 100);
            var exactTo = new DateTime(2027, 6, 10, 14, 0, 0, 200);

            _db.InsertEntry(new SQLiteEntry
            {
                Name = "Before",
                Description = "ms",
                LaunchType = LaunchType.Startup,
                Status = Status.Done,
                StatusDate = exactFrom.AddMilliseconds(-1),
                WorkflowId = 1,
                JobId = System.Guid.NewGuid().ToString(),
                Logs = string.Empty
            });
            _db.InsertEntry(new SQLiteEntry
            {
                Name = "StartBoundary",
                Description = "ms",
                LaunchType = LaunchType.Startup,
                Status = Status.Done,
                StatusDate = exactFrom,
                WorkflowId = 1,
                JobId = System.Guid.NewGuid().ToString(),
                Logs = string.Empty
            });
            _db.InsertEntry(new SQLiteEntry
            {
                Name = "EndBoundary",
                Description = "ms",
                LaunchType = LaunchType.Startup,
                Status = Status.Done,
                StatusDate = exactTo,
                WorkflowId = 1,
                JobId = System.Guid.NewGuid().ToString(),
                Logs = string.Empty
            });
            _db.InsertEntry(new SQLiteEntry
            {
                Name = "After",
                Description = "ms",
                LaunchType = LaunchType.Startup,
                Status = Status.Done,
                StatusDate = exactTo.AddMilliseconds(1),
                WorkflowId = 1,
                JobId = System.Guid.NewGuid().ToString(),
                Logs = string.Empty
            });

            var results = _db.GetEntries("ms", exactFrom, exactTo, 1, 10, EntryOrderBy.StatusDateAscending).ToList();
            Assert.AreEqual(2, results.Count);
            Assert.AreEqual("StartBoundary", results[0].Name);
            Assert.AreEqual("EndBoundary", results[1].Name);
        }

        [TestMethod]
        public void Regression_SqlInjectionInTextFields_IsSafelyParameterized()
        {
            const string sqli = "' OR '1'='1'; DROP TABLE USERS; --";

            _db.InsertUser(new SQLiteUser
            {
                Username = sqli,
                Password = sqli,
                Email = sqli,
                UserProfile = UserProfile.Restricted,
                CreatedOn = DateTime.Now,
                ModifiedOn = DateTime.MinValue
            });

            var fetchedUser = _db.GetUser(sqli);
            Assert.IsNotNull(fetchedUser);
            Assert.AreEqual(sqli, fetchedUser.Username);
            Assert.AreEqual(sqli, _db.GetPassword(sqli));

            // Ensure admin and USERS table are untouched and keyword search does not bypass filtering.
            Assert.IsNotNull(_db.GetUser("admin"));
            Assert.AreEqual(1, _db.GetUsers("' OR '1'='1", UserOrderBy.UsernameAscending).Count());
            Assert.AreEqual(0, _db.GetAdministrators("' OR '1'='1", UserOrderBy.UsernameAscending).Count());

            var wfId = _db.InsertWorkflow(new SQLiteWorkflow { Xml = "<Workflow>" + sqli + "</Workflow>" });
            StringAssert.Contains(_db.GetWorkflow(wfId).Xml, sqli);

            var entryDate = DateTime.Now;
            _db.InsertEntry(new SQLiteEntry
            {
                Name = sqli,
                Description = sqli,
                LaunchType = LaunchType.Startup,
                Status = Status.Done,
                StatusDate = entryDate,
                WorkflowId = 999,
                JobId = System.Guid.NewGuid().ToString(),
                Logs = sqli
            });
            Assert.AreEqual(sqli, _db.GetEntry(999).Name);
            Assert.AreEqual(0, _db.GetEntries("' OR 1=1 --", entryDate.AddDays(-1), entryDate.AddDays(1), 1, 10, EntryOrderBy.NameAscending).Count());
            Assert.AreEqual(0, _db.GetEntriesCount("' OR 1=1 --", entryDate.AddDays(-1), entryDate.AddDays(1)));

            _db.InsertHistoryEntry(new SQLiteHistoryEntry
            {
                Name = sqli,
                Description = sqli,
                LaunchType = LaunchType.Startup,
                Status = Status.Done,
                StatusDate = entryDate,
                WorkflowId = 999,
                Logs = sqli
            });
            Assert.AreEqual(0, _db.GetHistoryEntries("' OR 1=1 --").Count());
            Assert.AreEqual(0, _db.GetHistoryEntriesCount("' OR 1=1 --"));

            var adminId = _db.GetUser("admin").GetDbId();
            var recordId = _db.InsertRecord(new SQLiteRecord
            {
                Name = sqli,
                Description = sqli,
                Approved = false,
                StartDate = entryDate,
                EndDate = null,
                Comments = sqli,
                ManagerComments = sqli,
                CreatedBy = adminId,
                ModifiedBy = string.Empty,
                ModifiedOn = null,
                AssignedTo = adminId,
                AssignedOn = entryDate
            });
            Assert.AreEqual(sqli, _db.GetRecord(recordId).Name);
            Assert.AreEqual(0, _db.GetRecords("' OR 1=1 --").Count());
            Assert.AreEqual(0, _db.GetRecordsCreatedByOrAssignedTo(adminId, adminId, "' OR 1=1 --").Count());

            var versionId = _db.InsertVersion(new SQLiteVersion
            {
                RecordId = recordId,
                FilePath = sqli
            });
            Assert.AreEqual(sqli, _db.GetLatestVersion(recordId).FilePath);

            var notifId = _db.InsertNotification(new SQLiteNotification
            {
                AssignedBy = adminId,
                AssignedTo = adminId,
                AssignedOn = entryDate,
                Message = sqli,
                IsRead = false
            });
            Assert.AreEqual(0, _db.GetNotifications(adminId, "' OR 1=1 --").Count());

            _db.DeleteNotifications(new[] { notifId });
            _db.DeleteVersions(new[] { versionId });
            _db.DeleteRecords(new[] { recordId });
            _db.DeleteUser(sqli, sqli);
            Assert.IsNull(_db.GetUser(sqli));
        }

        [TestMethod]
        public void Regression_InvalidIdsInBatchMethods_ThrowArgumentException()
        {
            var badIds = new[] { "1", "2; DROP TABLE USERS;--" };

            AssertThrows<ArgumentException>(() => _db.DeleteWorkflows(badIds));
            AssertThrows<ArgumentException>(() => _db.DeleteRecords(badIds));
            AssertThrows<ArgumentException>(() => _db.DeleteVersions(badIds));
            AssertThrows<ArgumentException>(() => _db.MarkNotificationsAsRead(badIds));
            AssertThrows<ArgumentException>(() => _db.MarkNotificationsAsUnread(badIds));
            AssertThrows<ArgumentException>(() => _db.DeleteNotifications(badIds));
        }

        [TestMethod]
        public void Regression_NullAndEmptyBatchArrays_AreNoOps()
        {
            _db.DeleteWorkflows(null);
            _db.DeleteWorkflows(new string[0]);
            _db.DeleteRecords(null);
            _db.DeleteRecords(new string[0]);
            _db.DeleteVersions(null);
            _db.DeleteVersions(new string[0]);
            _db.MarkNotificationsAsRead(null);
            _db.MarkNotificationsAsRead(new string[0]);
            _db.MarkNotificationsAsUnread(null);
            _db.MarkNotificationsAsUnread(new string[0]);
            _db.DeleteNotifications(null);
            _db.DeleteNotifications(new string[0]);
        }

        #endregion
    }
}