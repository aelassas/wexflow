using Oracle.ManagedDataAccess.Client;
using System;
using System.Collections.Generic;
using System.Text;

namespace Wexflow.Core.Db.Oracle
{
    public sealed class Db : Core.Db.Db
    {
        private static readonly object _padlock = new object();

        private static string _connectionString;

        public Db(string connectionString) : base(connectionString)
        {
            _connectionString = connectionString;
            var helper = new Helper(connectionString);
            helper.CreateTableIfNotExists(Core.Db.Entry.DOCUMENT_NAME, Entry.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.HistoryEntry.DOCUMENT_NAME, HistoryEntry.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.StatusCount.DOCUMENT_NAME, StatusCount.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.User.DOCUMENT_NAME, User.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.UserWorkflow.DOCUMENT_NAME, UserWorkflow.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.Workflow.DOCUMENT_NAME, Workflow.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.Version.DOCUMENT_NAME, Version.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.Record.DOCUMENT_NAME, Record.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.Notification.DOCUMENT_NAME, Notification.TABLE_STRUCT);
            helper.CreateTableIfNotExists(Core.Db.Approver.DOCUMENT_NAME, Approver.TABLE_STRUCT);
        }

        private static int[] ParseIds(string[] ids, string paramName)
        {
            var parsedIds = new int[ids.Length];

            for (var i = 0; i < ids.Length; i++)
            {
                if (!int.TryParse(ids[i], out var parsed))
                {
                    throw new ArgumentException("Invalid id.", paramName);
                }

                parsedIds[i] = parsed;
            }

            return parsedIds;
        }

        private static string AddIdParameters(OracleCommand command, int[] ids)
        {
            var builder = new StringBuilder("(");

            for (var i = 0; i < ids.Length; i++)
            {
                var paramName = ":id" + i;
                _ = builder.Append(paramName);
                _ = i < ids.Length - 1 ? builder.Append(", ") : builder.Append(')');
                _ = command.Parameters.Add(new OracleParameter(paramName, ids[i]));
            }

            return builder.ToString();
        }

        public override void Init()
        {
            // StatusCount
            ClearStatusCount();

            var statusCount = new StatusCount
            {
                PendingCount = 0,
                RunningCount = 0,
                DoneCount = 0,
                FailedCount = 0,
                WarningCount = 0,
                DisabledCount = 0,
                StoppedCount = 0
            };

            using (var conn = new OracleConnection(_connectionString))
            {
                conn.Open();

                using (var command = new OracleCommand("INSERT INTO " + Core.Db.StatusCount.DOCUMENT_NAME + "("
                    + StatusCount.COLUMN_NAME_PENDING_COUNT + ", "
                    + StatusCount.COLUMN_NAME_RUNNING_COUNT + ", "
                    + StatusCount.COLUMN_NAME_DONE_COUNT + ", "
                    + StatusCount.COLUMN_NAME_FAILED_COUNT + ", "
                    + StatusCount.COLUMN_NAME_WARNING_COUNT + ", "
                    + StatusCount.COLUMN_NAME_DISABLED_COUNT + ", "
                    + StatusCount.COLUMN_NAME_STOPPED_COUNT + ", "
                    + StatusCount.COLUMN_NAME_REJECTED_COUNT + ") VALUES("
                    + ":pendingCount, :runningCount, :doneCount, :failedCount, "
                    + ":warningCount, :disabledCount, :stoppedCount, :rejectedCount)"
                    , conn))
                {
                    command.BindByName = true;
                    _ = command.Parameters.Add(new OracleParameter(":pendingCount", statusCount.PendingCount));
                    _ = command.Parameters.Add(new OracleParameter(":runningCount", statusCount.RunningCount));
                    _ = command.Parameters.Add(new OracleParameter(":doneCount", statusCount.DoneCount));
                    _ = command.Parameters.Add(new OracleParameter(":failedCount", statusCount.FailedCount));
                    _ = command.Parameters.Add(new OracleParameter(":warningCount", statusCount.WarningCount));
                    _ = command.Parameters.Add(new OracleParameter(":disabledCount", statusCount.DisabledCount));
                    _ = command.Parameters.Add(new OracleParameter(":stoppedCount", statusCount.StoppedCount));
                    _ = command.Parameters.Add(new OracleParameter(":rejectedCount", statusCount.RejectedCount));
                    _ = command.ExecuteNonQuery();
                }
            }

            // Entries
            ClearEntries();

            // Insert default user if necessary
            using (var conn = new OracleConnection(_connectionString))
            {
                conn.Open();

                using (var command = new OracleCommand("SELECT COUNT(*) FROM " + Core.Db.User.DOCUMENT_NAME, conn))
                {
                    var usersCount = Convert.ToInt64((decimal)command.ExecuteScalar());

                    if (usersCount == 0)
                    {
                        InsertDefaultUser();
                    }
                }
            }
        }

        public override bool CheckUserWorkflow(string userId, string workflowId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT COUNT(*) FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_USER_ID + " = :userId"
                        + " AND " + UserWorkflow.COLUMN_NAME_WORKFLOW_ID + " = :workflowId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(userId)));
                        _ = command.Parameters.Add(new OracleParameter(":workflowId", int.Parse(workflowId)));
                        var count = Convert.ToInt64((decimal)command.ExecuteScalar());

                        return count > 0;
                    }
                }
            }
        }

        public override void ClearEntries()
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.Entry.DOCUMENT_NAME, conn))
                    {
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void ClearStatusCount()
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.StatusCount.DOCUMENT_NAME, conn))
                    {
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteUser(string username, string password)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_USERNAME + " = :username"
                        + " AND " + User.COLUMN_NAME_PASSWORD + " = :password"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":username", username ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":password", password ?? string.Empty));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteUserWorkflowRelationsByUserId(string userId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_USER_ID + " = :userId", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(userId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteUserWorkflowRelationsByWorkflowId(string workflowDbId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_WORKFLOW_ID + " = :workflowDbId", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":workflowDbId", int.Parse(workflowDbId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteWorkflow(string id)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.Workflow.DOCUMENT_NAME
                        + " WHERE " + Workflow.COLUMN_NAME_ID + " = :id", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":id", int.Parse(id)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteWorkflows(string[] ids)
        {
            lock (_padlock)
            {
                if (ids == null || ids.Length == 0)
                {
                    return;
                }

                var parsedIds = ParseIds(ids, nameof(ids));

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand())
                    {
                        command.Connection = conn;
                        command.BindByName = true;
                        var inClause = AddIdParameters(command, parsedIds);
                        command.CommandText = "DELETE FROM " + Core.Db.Workflow.DOCUMENT_NAME
                            + " WHERE " + Workflow.COLUMN_NAME_ID + " IN " + inClause;
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override IEnumerable<Core.Db.User> GetAdministrators(string keyword, UserOrderBy uo)
        {
            lock (_padlock)
            {
                var admins = new List<User>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + User.COLUMN_NAME_USERNAME + ")" + " LIKE :keyword"
                        + " AND " + User.COLUMN_NAME_USER_PROFILE + " = :userProfile)"
                        + " ORDER BY " + User.COLUMN_NAME_USERNAME + (uo == UserOrderBy.UsernameAscending ? " ASC" : " DESC")
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":userProfile", (int)UserProfile.Administrator));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var admin = new User
                                {
                                    Id = Convert.ToInt64((decimal)reader[User.COLUMN_NAME_ID]),
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = reader[User.COLUMN_NAME_EMAIL] == DBNull.Value ? string.Empty : (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)Convert.ToInt32((decimal)reader[User.COLUMN_NAME_USER_PROFILE]),
                                    CreatedOn = (DateTime)reader[User.COLUMN_NAME_CREATED_ON],
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : (DateTime)reader[User.COLUMN_NAME_MODIFIED_ON]
                                };

                                admins.Add(admin);
                            }
                        }
                    }
                }

                return admins;
            }
        }

        public override IEnumerable<Core.Db.Entry> GetEntries()
        {
            lock (_padlock)
            {
                var entries = new List<Entry>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Entry.COLUMN_NAME_ID + ", "
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME, conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = Convert.ToInt64((decimal)reader[Entry.COLUMN_NAME_ID]),
                                    Name = reader[Entry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = reader[Entry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_LAUNCH_TYPE]),
                                    Status = (Status)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_STATUS]),
                                    StatusDate = (DateTime)reader[Entry.COLUMN_NAME_STATUS_DATE],
                                    WorkflowId = Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_WORKFLOW_ID]),
                                    JobId = reader[Entry.COLUMN_NAME_JOB_ID] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_JOB_ID]
                                };

                                entries.Add(entry);
                            }
                        }
                    }
                }

                return entries;
            }
        }

        public override IEnumerable<Core.Db.Entry> GetEntries(string keyword, DateTime from, DateTime to, int page, int entriesCount, EntryOrderBy eo)
        {
            lock (_padlock)
            {
                var entries = new List<Entry>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    var sqlBuilder = new StringBuilder("SELECT "
                        + Entry.COLUMN_NAME_ID + ", "
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + Entry.COLUMN_NAME_NAME + ") LIKE :keyword"
                        + " OR " + "LOWER(" + Entry.COLUMN_NAME_DESCRIPTION + ") LIKE :keyword)"
                        + " AND (" + Entry.COLUMN_NAME_STATUS_DATE + " BETWEEN :fromDate AND :toDate)"
                        + " ORDER BY ");

                    switch (eo)
                    {
                        case EntryOrderBy.StatusDateAscending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_STATUS_DATE).Append(" ASC");
                            break;

                        case EntryOrderBy.StatusDateDescending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_STATUS_DATE).Append(" DESC");
                            break;

                        case EntryOrderBy.WorkflowIdAscending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_WORKFLOW_ID).Append(" ASC");
                            break;

                        case EntryOrderBy.WorkflowIdDescending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_WORKFLOW_ID).Append(" DESC");
                            break;

                        case EntryOrderBy.NameAscending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_NAME).Append(" ASC");
                            break;

                        case EntryOrderBy.NameDescending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_NAME).Append(" DESC");
                            break;

                        case EntryOrderBy.LaunchTypeAscending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_LAUNCH_TYPE).Append(" ASC");
                            break;

                        case EntryOrderBy.LaunchTypeDescending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_LAUNCH_TYPE).Append(" DESC");
                            break;

                        case EntryOrderBy.DescriptionAscending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_DESCRIPTION).Append(" ASC");
                            break;

                        case EntryOrderBy.DescriptionDescending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_DESCRIPTION).Append(" DESC");
                            break;

                        case EntryOrderBy.StatusAscending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_STATUS).Append(" ASC");
                            break;

                        case EntryOrderBy.StatusDescending:

                            _ = sqlBuilder.Append(Entry.COLUMN_NAME_STATUS).Append(" DESC");
                            break;

                        default:
                            break;
                    }

                    _ = sqlBuilder.Append(" OFFSET :offset ROWS FETCH NEXT :limit ROWS ONLY");

                    using (var command = new OracleCommand(sqlBuilder.ToString(), conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":fromDate", OracleDbType.TimeStamp) { Value = from });
                        _ = command.Parameters.Add(new OracleParameter(":toDate", OracleDbType.TimeStamp) { Value = to });
                        _ = command.Parameters.Add(new OracleParameter(":offset", (page - 1) * entriesCount));
                        _ = command.Parameters.Add(new OracleParameter(":limit", entriesCount));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = Convert.ToInt64((decimal)reader[Entry.COLUMN_NAME_ID]),
                                    Name = reader[Entry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = reader[Entry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_LAUNCH_TYPE]),
                                    Status = (Status)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_STATUS]),
                                    StatusDate = (DateTime)reader[Entry.COLUMN_NAME_STATUS_DATE],
                                    WorkflowId = Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_WORKFLOW_ID]),
                                    JobId = reader[Entry.COLUMN_NAME_JOB_ID] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_JOB_ID]
                                };

                                entries.Add(entry);
                            }
                        }
                    }
                }

                return entries;
            }
        }

        public override long GetEntriesCount(string keyword, DateTime from, DateTime to)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + Entry.COLUMN_NAME_NAME + ") LIKE :keyword"
                        + " OR " + "LOWER(" + Entry.COLUMN_NAME_DESCRIPTION + ") LIKE :keyword)"
                        + " AND (" + Entry.COLUMN_NAME_STATUS_DATE + " BETWEEN :fromDate AND :toDate)", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":fromDate", OracleDbType.TimeStamp) { Value = from });
                        _ = command.Parameters.Add(new OracleParameter(":toDate", OracleDbType.TimeStamp) { Value = to });
                        var count = (decimal)command.ExecuteScalar();

                        return Convert.ToInt64(count);
                    }
                }
            }
        }

        public override Core.Db.Entry GetEntry(int workflowId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Entry.COLUMN_NAME_ID + ", "
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE " + Entry.COLUMN_NAME_WORKFLOW_ID + " = :workflowId"
                        + " ORDER BY " + Entry.COLUMN_NAME_STATUS_DATE + " DESC"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":workflowId", workflowId));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = Convert.ToInt64((decimal)reader[Entry.COLUMN_NAME_ID]),
                                    Name = reader[Entry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = reader[Entry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_LAUNCH_TYPE]),
                                    Status = (Status)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_STATUS]),
                                    StatusDate = (DateTime)reader[Entry.COLUMN_NAME_STATUS_DATE],
                                    WorkflowId = Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_WORKFLOW_ID]),
                                    JobId = reader[Entry.COLUMN_NAME_JOB_ID] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_JOB_ID]
                                };

                                return entry;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override Core.Db.Entry GetEntry(int workflowId, Guid jobId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Entry.COLUMN_NAME_ID + ", "
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE (" + Entry.COLUMN_NAME_WORKFLOW_ID + " = :workflowId"
                        + " AND " + Entry.COLUMN_NAME_JOB_ID + " = :jobId)", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":workflowId", workflowId));
                        _ = command.Parameters.Add(new OracleParameter(":jobId", jobId.ToString()));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = Convert.ToInt64((decimal)reader[Entry.COLUMN_NAME_ID]),
                                    Name = reader[Entry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = reader[Entry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_LAUNCH_TYPE]),
                                    Status = (Status)Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_STATUS]),
                                    StatusDate = (DateTime)reader[Entry.COLUMN_NAME_STATUS_DATE],
                                    WorkflowId = Convert.ToInt32((decimal)reader[Entry.COLUMN_NAME_WORKFLOW_ID]),
                                    JobId = reader[Entry.COLUMN_NAME_JOB_ID] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_JOB_ID]
                                };

                                return entry;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override DateTime GetEntryStatusDateMax()
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + Entry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE rownum = 1"
                        + " ORDER BY " + Entry.COLUMN_NAME_STATUS_DATE + " DESC", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusDate = (DateTime)reader[Entry.COLUMN_NAME_STATUS_DATE];

                                return statusDate;
                            }
                        }
                    }
                }

                return DateTime.Now;
            }
        }

        public override DateTime GetEntryStatusDateMin()
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + Entry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE rownum = 1"
                        + " ORDER BY " + Entry.COLUMN_NAME_STATUS_DATE + " ASC", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusDate = (DateTime)reader[Entry.COLUMN_NAME_STATUS_DATE];

                                return statusDate;
                            }
                        }
                    }
                }

                return DateTime.Now;
            }
        }

        public override IEnumerable<Core.Db.HistoryEntry> GetHistoryEntries()
        {
            lock (_padlock)
            {
                var entries = new List<HistoryEntry>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + HistoryEntry.COLUMN_NAME_ID + ", "
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME, conn))
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var entry = new HistoryEntry
                            {
                                Id = Convert.ToInt64((decimal)reader[HistoryEntry.COLUMN_NAME_ID]),
                                Name = reader[HistoryEntry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                Description = reader[HistoryEntry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE]),
                                Status = (Status)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_STATUS]),
                                StatusDate = (DateTime)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE],
                                WorkflowId = Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]),
                            };

                            entries.Add(entry);
                        }
                    }
                }

                return entries;
            }
        }

        public override IEnumerable<Core.Db.HistoryEntry> GetHistoryEntries(string keyword)
        {
            lock (_padlock)
            {
                var entries = new List<HistoryEntry>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + HistoryEntry.COLUMN_NAME_ID + ", "
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE :keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE :keyword", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new HistoryEntry
                                {
                                    Id = Convert.ToInt64((decimal)reader[HistoryEntry.COLUMN_NAME_ID]),
                                    Name = reader[HistoryEntry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                    Description = reader[HistoryEntry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE]),
                                    Status = (Status)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_STATUS]),
                                    StatusDate = (DateTime)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE],
                                    WorkflowId = Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]),
                                };

                                entries.Add(entry);
                            }
                        }
                    }
                }

                return entries;
            }
        }

        public override IEnumerable<Core.Db.HistoryEntry> GetHistoryEntries(string keyword, int page, int entriesCount)
        {
            lock (_padlock)
            {
                var entries = new List<HistoryEntry>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + HistoryEntry.COLUMN_NAME_ID + ", "
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE :keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE :keyword"
                        + " OFFSET :offset ROWS FETCH NEXT :limit ROWS ONLY"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":offset", (page - 1) * entriesCount));
                        _ = command.Parameters.Add(new OracleParameter(":limit", entriesCount));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new HistoryEntry
                                {
                                    Id = Convert.ToInt64((decimal)reader[HistoryEntry.COLUMN_NAME_ID]),
                                    Name = reader[HistoryEntry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                    Description = reader[HistoryEntry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE]),
                                    Status = (Status)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_STATUS]),
                                    StatusDate = (DateTime)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE],
                                    WorkflowId = Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]),
                                };

                                entries.Add(entry);
                            }
                        }
                    }
                }
                return entries;
            }
        }

        public override IEnumerable<Core.Db.HistoryEntry> GetHistoryEntries(string keyword, DateTime from, DateTime to, int page, int entriesCount, EntryOrderBy heo)
        {
            lock (_padlock)
            {
                var entries = new List<HistoryEntry>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    var sqlBuilder = new StringBuilder("SELECT "
                        + HistoryEntry.COLUMN_NAME_ID + ", "
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE :keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE :keyword)"
                        + " AND (" + HistoryEntry.COLUMN_NAME_STATUS_DATE + " BETWEEN :fromDate AND :toDate)"
                        + " ORDER BY ");

                    switch (heo)
                    {
                        case EntryOrderBy.StatusDateAscending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_STATUS_DATE).Append(" ASC");
                            break;

                        case EntryOrderBy.StatusDateDescending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_STATUS_DATE).Append(" DESC");
                            break;

                        case EntryOrderBy.WorkflowIdAscending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_WORKFLOW_ID).Append(" ASC");
                            break;

                        case EntryOrderBy.WorkflowIdDescending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_WORKFLOW_ID).Append(" DESC");
                            break;

                        case EntryOrderBy.NameAscending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_NAME).Append(" ASC");
                            break;

                        case EntryOrderBy.NameDescending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_NAME).Append(" DESC");
                            break;

                        case EntryOrderBy.LaunchTypeAscending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_LAUNCH_TYPE).Append(" ASC");
                            break;

                        case EntryOrderBy.LaunchTypeDescending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_LAUNCH_TYPE).Append(" DESC");
                            break;

                        case EntryOrderBy.DescriptionAscending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_DESCRIPTION).Append(" ASC");
                            break;

                        case EntryOrderBy.DescriptionDescending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_DESCRIPTION).Append(" DESC");
                            break;

                        case EntryOrderBy.StatusAscending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_STATUS).Append(" ASC");
                            break;

                        case EntryOrderBy.StatusDescending:

                            _ = sqlBuilder.Append(HistoryEntry.COLUMN_NAME_STATUS).Append(" DESC");
                            break;

                        default:
                            break;
                    }

                    _ = sqlBuilder.Append(" OFFSET :offset ROWS FETCH NEXT :limit ROWS ONLY");

                    using (var command = new OracleCommand(sqlBuilder.ToString(), conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":fromDate", OracleDbType.TimeStamp) { Value = from });
                        _ = command.Parameters.Add(new OracleParameter(":toDate", OracleDbType.TimeStamp) { Value = to });
                        _ = command.Parameters.Add(new OracleParameter(":offset", (page - 1) * entriesCount));
                        _ = command.Parameters.Add(new OracleParameter(":limit", entriesCount));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new HistoryEntry
                                {
                                    Id = Convert.ToInt64((decimal)reader[HistoryEntry.COLUMN_NAME_ID]),
                                    Name = reader[HistoryEntry.COLUMN_NAME_NAME] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                    Description = reader[HistoryEntry.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE]),
                                    Status = (Status)Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_STATUS]),
                                    StatusDate = (DateTime)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE],
                                    WorkflowId = Convert.ToInt32((decimal)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]),
                                };

                                entries.Add(entry);
                            }
                        }
                    }
                }

                return entries;
            }
        }

        public override long GetHistoryEntriesCount(string keyword)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE :keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE :keyword", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        var count = (decimal)command.ExecuteScalar();

                        return Convert.ToInt64(count);
                    }
                }
            }
        }

        public override long GetHistoryEntriesCount(string keyword, DateTime from, DateTime to)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE :keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE :keyword)"
                        + " AND (" + HistoryEntry.COLUMN_NAME_STATUS_DATE + " BETWEEN :fromDate AND :toDate)", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":fromDate", OracleDbType.TimeStamp) { Value = from });
                        _ = command.Parameters.Add(new OracleParameter(":toDate", OracleDbType.TimeStamp) { Value = to });
                        var count = (decimal)command.ExecuteScalar();

                        return Convert.ToInt64(count);
                    }
                }
            }
        }

        public override DateTime GetHistoryEntryStatusDateMax()
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + HistoryEntry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE rownum = 1"
                        + " ORDER BY " + HistoryEntry.COLUMN_NAME_STATUS_DATE + " DESC", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusDate = (DateTime)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE];

                                return statusDate;
                            }
                        }
                    }
                }

                return DateTime.Now;
            }
        }

        public override DateTime GetHistoryEntryStatusDateMin()
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + HistoryEntry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE rownum = 1"
                        + " ORDER BY " + HistoryEntry.COLUMN_NAME_STATUS_DATE + " ASC", conn))
                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            var statusDate = (DateTime)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE];

                            return statusDate;
                        }
                    }
                }

                return DateTime.Now;
            }
        }

        public override string GetPassword(string username)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + User.COLUMN_NAME_PASSWORD
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_USERNAME + " = :username"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":username", username ?? string.Empty));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var password = (string)reader[User.COLUMN_NAME_PASSWORD];

                                return password;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override Core.Db.StatusCount GetStatusCount()
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + StatusCount.COLUMN_NAME_ID + ", "
                        + StatusCount.COLUMN_NAME_PENDING_COUNT + ", "
                        + StatusCount.COLUMN_NAME_RUNNING_COUNT + ", "
                        + StatusCount.COLUMN_NAME_DONE_COUNT + ", "
                        + StatusCount.COLUMN_NAME_FAILED_COUNT + ", "
                        + StatusCount.COLUMN_NAME_WARNING_COUNT + ", "
                        + StatusCount.COLUMN_NAME_DISABLED_COUNT + ", "
                        + StatusCount.COLUMN_NAME_STOPPED_COUNT + ", "
                        + StatusCount.COLUMN_NAME_REJECTED_COUNT
                        + " FROM " + Core.Db.StatusCount.DOCUMENT_NAME
                        , conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusCount = new StatusCount
                                {
                                    Id = Convert.ToInt64((decimal)reader[StatusCount.COLUMN_NAME_ID]),
                                    PendingCount = Convert.ToInt32((decimal)reader[StatusCount.COLUMN_NAME_PENDING_COUNT]),
                                    RunningCount = Convert.ToInt32(reader[StatusCount.COLUMN_NAME_RUNNING_COUNT]),
                                    DoneCount = Convert.ToInt32(reader[StatusCount.COLUMN_NAME_DONE_COUNT]),
                                    FailedCount = Convert.ToInt32(reader[StatusCount.COLUMN_NAME_FAILED_COUNT]),
                                    WarningCount = Convert.ToInt32(reader[StatusCount.COLUMN_NAME_WARNING_COUNT]),
                                    DisabledCount = Convert.ToInt32(reader[StatusCount.COLUMN_NAME_DISABLED_COUNT]),
                                    StoppedCount = Convert.ToInt32(reader[StatusCount.COLUMN_NAME_STOPPED_COUNT]),
                                    RejectedCount = Convert.ToInt32(reader[StatusCount.COLUMN_NAME_REJECTED_COUNT])
                                };

                                return statusCount;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override Core.Db.User GetUser(string username)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_USERNAME + " = :username"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":username", username ?? string.Empty));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var user = new User
                                {
                                    Id = Convert.ToInt64((decimal)reader[User.COLUMN_NAME_ID]),
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = reader[User.COLUMN_NAME_EMAIL] == DBNull.Value ? string.Empty : (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)Convert.ToInt32((decimal)reader[User.COLUMN_NAME_USER_PROFILE]),
                                    CreatedOn = (DateTime)reader[User.COLUMN_NAME_CREATED_ON],
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : (DateTime)reader[User.COLUMN_NAME_MODIFIED_ON]
                                };

                                return user;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override Core.Db.User GetUserById(string userId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_ID + " = :userId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(userId)));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var user = new User
                                {
                                    Id = Convert.ToInt64((decimal)reader[User.COLUMN_NAME_ID]),
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = reader[User.COLUMN_NAME_EMAIL] == DBNull.Value ? string.Empty : (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)Convert.ToInt32((decimal)reader[User.COLUMN_NAME_USER_PROFILE]),
                                    CreatedOn = (DateTime)reader[User.COLUMN_NAME_CREATED_ON],
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : (DateTime)reader[User.COLUMN_NAME_MODIFIED_ON]
                                };

                                return user;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override IEnumerable<Core.Db.User> GetUsers()
        {
            lock (_padlock)
            {
                var users = new List<User>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        , conn))
                    using (var reader = command.ExecuteReader())
                    {
                        while (reader.Read())
                        {
                            var user = new User
                            {
                                Id = Convert.ToInt64((decimal)reader[User.COLUMN_NAME_ID]),
                                Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                Email = reader[User.COLUMN_NAME_EMAIL] == DBNull.Value ? string.Empty : (string)reader[User.COLUMN_NAME_EMAIL],
                                UserProfile = (UserProfile)Convert.ToInt32((decimal)reader[User.COLUMN_NAME_USER_PROFILE]),
                                CreatedOn = (DateTime)reader[User.COLUMN_NAME_CREATED_ON],
                                ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : (DateTime)reader[User.COLUMN_NAME_MODIFIED_ON]
                            };

                            users.Add(user);
                        }
                    }
                }

                return users;
            }
        }

        public override IEnumerable<Core.Db.User> GetUsers(string keyword, UserOrderBy uo)
        {
            lock (_padlock)
            {
                var users = new List<User>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + User.COLUMN_NAME_USERNAME + ")" + " LIKE :keyword"
                        + " ORDER BY " + User.COLUMN_NAME_USERNAME + (uo == UserOrderBy.UsernameAscending ? " ASC" : " DESC")
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var user = new User
                                {
                                    Id = Convert.ToInt64((decimal)reader[User.COLUMN_NAME_ID]),
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = reader[User.COLUMN_NAME_EMAIL] == DBNull.Value ? string.Empty : (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)Convert.ToInt32((decimal)reader[User.COLUMN_NAME_USER_PROFILE]),
                                    CreatedOn = (DateTime)reader[User.COLUMN_NAME_CREATED_ON],
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : (DateTime)reader[User.COLUMN_NAME_MODIFIED_ON]
                                };

                                users.Add(user);
                            }
                        }
                    }
                }

                return users;
            }
        }

        public override IEnumerable<string> GetUserWorkflows(string userId)
        {
            lock (_padlock)
            {
                var workflowIds = new List<string>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + UserWorkflow.COLUMN_NAME_ID + ", "
                        + UserWorkflow.COLUMN_NAME_USER_ID + ", "
                        + UserWorkflow.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_USER_ID + " = :userId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(userId)));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var workflowId = Convert.ToInt64((decimal)reader[UserWorkflow.COLUMN_NAME_WORKFLOW_ID]);

                                workflowIds.Add(workflowId.ToString());
                            }
                        }
                    }
                }

                return workflowIds;
            }
        }

        public override Core.Db.Workflow GetWorkflow(string id)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + Workflow.COLUMN_NAME_ID + ", "
                        + Workflow.COLUMN_NAME_XML
                        + " FROM " + Core.Db.Workflow.DOCUMENT_NAME
                        + " WHERE " + Workflow.COLUMN_NAME_ID + " = :id", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":id", int.Parse(id)));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var workflow = new Workflow
                                {
                                    Id = Convert.ToInt64((decimal)reader[Workflow.COLUMN_NAME_ID]),
                                    Xml = (string)reader[Workflow.COLUMN_NAME_XML]
                                };

                                return workflow;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override IEnumerable<Core.Db.Workflow> GetWorkflows()
        {
            lock (_padlock)
            {
                var workflows = new List<Core.Db.Workflow>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + Workflow.COLUMN_NAME_ID + ", "
                        + Workflow.COLUMN_NAME_XML
                        + " FROM " + Core.Db.Workflow.DOCUMENT_NAME, conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var workflow = new Workflow
                                {
                                    Id = Convert.ToInt64((decimal)reader[Workflow.COLUMN_NAME_ID]),
                                    Xml = (string)reader[Workflow.COLUMN_NAME_XML]
                                };

                                workflows.Add(workflow);
                            }
                        }
                    }
                }

                return workflows;
            }
        }

        private static void IncrementStatusCountColumn(string statusCountColumnName)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.StatusCount.DOCUMENT_NAME + " SET " + statusCountColumnName + " = " + statusCountColumnName + " + 1", conn))
                    {
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void IncrementDisabledCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_DISABLED_COUNT);
        }

        public override void IncrementRejectedCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_REJECTED_COUNT);
        }

        public override void IncrementDoneCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_DONE_COUNT);
        }

        public override void IncrementFailedCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_FAILED_COUNT);
        }

        public override void IncrementPendingCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_PENDING_COUNT);
        }

        public override void IncrementRunningCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_RUNNING_COUNT);
        }

        public override void IncrementStoppedCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_STOPPED_COUNT);
        }

        public override void IncrementWarningCount()
        {
            IncrementStatusCountColumn(StatusCount.COLUMN_NAME_WARNING_COUNT);
        }

        private static void DecrementStatusCountColumn(string statusCountColumnName)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.StatusCount.DOCUMENT_NAME + " SET " + statusCountColumnName + " = " + statusCountColumnName + " - 1", conn))
                    {
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DecrementPendingCount()
        {
            DecrementStatusCountColumn(StatusCount.COLUMN_NAME_PENDING_COUNT);
        }

        public override void DecrementRunningCount()
        {
            DecrementStatusCountColumn(StatusCount.COLUMN_NAME_RUNNING_COUNT);
        }

        public override void InsertEntry(Core.Db.Entry entry)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.Entry.DOCUMENT_NAME + "("
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID + ", "
                        + Entry.COLUMN_NAME_LOGS + ") VALUES("
                        + ":name, :description, :launchType, :statusDate, "
                        + ":status, :workflowId, :jobId, :logs)"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":name", entry.Name ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":description", entry.Description ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":launchType", (int)entry.LaunchType));
                        _ = command.Parameters.Add(new OracleParameter(":statusDate", OracleDbType.TimeStamp) { Value = entry.StatusDate });
                        _ = command.Parameters.Add(new OracleParameter(":status", (int)entry.Status));
                        _ = command.Parameters.Add(new OracleParameter(":workflowId", entry.WorkflowId));
                        _ = command.Parameters.Add(new OracleParameter(":jobId", entry.JobId ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":logs", OracleDbType.Clob) { Value = entry.Logs ?? string.Empty });
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void InsertHistoryEntry(Core.Db.HistoryEntry entry)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.HistoryEntry.DOCUMENT_NAME + "("
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + HistoryEntry.COLUMN_NAME_LOGS + ") VALUES("
                        + ":name, :description, :launchType, :statusDate, "
                        + ":status, :workflowId, :logs)"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":name", entry.Name ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":description", entry.Description ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":launchType", (int)entry.LaunchType));
                        _ = command.Parameters.Add(new OracleParameter(":statusDate", OracleDbType.TimeStamp) { Value = entry.StatusDate });
                        _ = command.Parameters.Add(new OracleParameter(":status", (int)entry.Status));
                        _ = command.Parameters.Add(new OracleParameter(":workflowId", entry.WorkflowId));
                        _ = command.Parameters.Add(new OracleParameter(":logs", OracleDbType.Clob) { Value = entry.Logs ?? string.Empty });
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void InsertUser(Core.Db.User user)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.User.DOCUMENT_NAME + "("
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON + ") VALUES("
                        + ":username, :password, :userProfile, :email, :createdOn, :modifiedOn)"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":username", user.Username ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":password", user.Password ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":userProfile", (int)user.UserProfile));
                        _ = command.Parameters.Add(new OracleParameter(":email", user.Email ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":createdOn", OracleDbType.TimeStamp) { Value = DateTime.Now });
                        _ = command.Parameters.Add(new OracleParameter(":modifiedOn", OracleDbType.TimeStamp) { Value = user.ModifiedOn == DateTime.MinValue ? (object)DBNull.Value : user.ModifiedOn });
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void InsertUserWorkflowRelation(Core.Db.UserWorkflow userWorkflow)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.UserWorkflow.DOCUMENT_NAME + "("
                        + UserWorkflow.COLUMN_NAME_USER_ID + ", "
                        + UserWorkflow.COLUMN_NAME_WORKFLOW_ID + ") VALUES(:userId, :workflowId)"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(userWorkflow.UserId)));
                        _ = command.Parameters.Add(new OracleParameter(":workflowId", int.Parse(userWorkflow.WorkflowId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override string InsertWorkflow(Core.Db.Workflow workflow)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.Workflow.DOCUMENT_NAME + "("
                        + Workflow.COLUMN_NAME_XML + ") VALUES(:xml) RETURNING " + Workflow.COLUMN_NAME_ID + " INTO :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":xml", OracleDbType.Clob) { Value = workflow.Xml ?? string.Empty });
                        _ = command.Parameters.Add(new OracleParameter
                        {
                            ParameterName = ":id",
                            DbType = System.Data.DbType.Decimal,
                            Direction = System.Data.ParameterDirection.Output
                        });

                        _ = command.ExecuteNonQuery();

                        var id = Convert.ToInt64(command.Parameters[":id"].Value).ToString();

                        return id;
                    }
                }
            }
        }

        public override void UpdateEntry(string id, Core.Db.Entry entry)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.Entry.DOCUMENT_NAME + " SET "
                        + Entry.COLUMN_NAME_NAME + " = :name, "
                        + Entry.COLUMN_NAME_DESCRIPTION + " = :description, "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + " = :launchType, "
                        + Entry.COLUMN_NAME_STATUS_DATE + " = :statusDate, "
                        + Entry.COLUMN_NAME_STATUS + " = :status, "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + " = :workflowId, "
                        + Entry.COLUMN_NAME_JOB_ID + " = :jobId, "
                        + Entry.COLUMN_NAME_LOGS + " = :logs"
                        + " WHERE "
                        + Entry.COLUMN_NAME_ID + " = :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":name", entry.Name ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":description", entry.Description ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":launchType", (int)entry.LaunchType));
                        _ = command.Parameters.Add(new OracleParameter(":statusDate", OracleDbType.TimeStamp) { Value = entry.StatusDate });
                        _ = command.Parameters.Add(new OracleParameter(":status", (int)entry.Status));
                        _ = command.Parameters.Add(new OracleParameter(":workflowId", entry.WorkflowId));
                        _ = command.Parameters.Add(new OracleParameter(":jobId", entry.JobId ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":logs", OracleDbType.Clob) { Value = entry.Logs ?? string.Empty });
                        _ = command.Parameters.Add(new OracleParameter(":id", int.Parse(id)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdatePassword(string username, string password)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.User.DOCUMENT_NAME + " SET "
                        + User.COLUMN_NAME_PASSWORD + " = :password"
                        + " WHERE "
                        + User.COLUMN_NAME_USERNAME + " = :username"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":password", password ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":username", username ?? string.Empty));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdateUser(string id, Core.Db.User user)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.User.DOCUMENT_NAME + " SET "
                        + User.COLUMN_NAME_USERNAME + " = :username, "
                        + User.COLUMN_NAME_PASSWORD + " = :password, "
                        + User.COLUMN_NAME_USER_PROFILE + " = :userProfile, "
                        + User.COLUMN_NAME_EMAIL + " = :email, "
                        + User.COLUMN_NAME_CREATED_ON + " = :createdOn, "
                        + User.COLUMN_NAME_MODIFIED_ON + " = :modifiedOn"
                        + " WHERE "
                        + User.COLUMN_NAME_ID + " = :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":username", user.Username ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":password", user.Password ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":userProfile", (int)user.UserProfile));
                        _ = command.Parameters.Add(new OracleParameter(":email", user.Email ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":createdOn", OracleDbType.TimeStamp) { Value = user.CreatedOn });
                        _ = command.Parameters.Add(new OracleParameter(":modifiedOn", OracleDbType.TimeStamp) { Value = DateTime.Now });
                        _ = command.Parameters.Add(new OracleParameter(":id", int.Parse(id)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdateUsernameAndEmailAndUserProfile(string userId, string username, string email, UserProfile up)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.User.DOCUMENT_NAME + " SET "
                        + User.COLUMN_NAME_USERNAME + " = :username, "
                        + User.COLUMN_NAME_USER_PROFILE + " = :userProfile, "
                        + User.COLUMN_NAME_EMAIL + " = :email, "
                        + User.COLUMN_NAME_MODIFIED_ON + " = :modifiedOn"
                        + " WHERE "
                        + User.COLUMN_NAME_ID + " = :userId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":username", username ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":userProfile", (int)up));
                        _ = command.Parameters.Add(new OracleParameter(":email", email ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":modifiedOn", OracleDbType.TimeStamp) { Value = DateTime.Now });
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(userId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdateWorkflow(string dbId, Core.Db.Workflow workflow)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.Workflow.DOCUMENT_NAME + " SET "
                        + Workflow.COLUMN_NAME_XML + " = :xml"
                        + " WHERE "
                        + User.COLUMN_NAME_ID + " = :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":xml", OracleDbType.Clob) { Value = workflow.Xml ?? string.Empty });
                        _ = command.Parameters.Add(new OracleParameter(":id", int.Parse(dbId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override string GetEntryLogs(string entryId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + Entry.COLUMN_NAME_LOGS
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE "
                        + Entry.COLUMN_NAME_ID + " = :entryId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":entryId", int.Parse(entryId)));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var logs = reader[Entry.COLUMN_NAME_LOGS] == DBNull.Value ? string.Empty : (string)reader[Entry.COLUMN_NAME_LOGS];
                                return logs;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override string GetHistoryEntryLogs(string entryId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT " + HistoryEntry.COLUMN_NAME_LOGS
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE "
                        + HistoryEntry.COLUMN_NAME_ID + " = :entryId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":entryId", int.Parse(entryId)));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var logs = reader[Entry.COLUMN_NAME_LOGS] == DBNull.Value ? string.Empty : (string)reader[HistoryEntry.COLUMN_NAME_LOGS];
                                return logs;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override IEnumerable<Core.Db.User> GetNonRestricedUsers()
        {
            lock (_padlock)
            {
                var users = new List<User>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE (" + User.COLUMN_NAME_USER_PROFILE + " = :superAdmin"
                        + " OR " + User.COLUMN_NAME_USER_PROFILE + " = :admin)"
                        + " ORDER BY " + User.COLUMN_NAME_USERNAME
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":superAdmin", (int)UserProfile.SuperAdministrator));
                        _ = command.Parameters.Add(new OracleParameter(":admin", (int)UserProfile.Administrator));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var admin = new User
                                {
                                    Id = Convert.ToInt64((decimal)reader[User.COLUMN_NAME_ID]),
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = reader[User.COLUMN_NAME_EMAIL] == DBNull.Value ? string.Empty : (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)Convert.ToInt32((decimal)reader[User.COLUMN_NAME_USER_PROFILE]),
                                    CreatedOn = (DateTime)reader[User.COLUMN_NAME_CREATED_ON],
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : (DateTime)reader[User.COLUMN_NAME_MODIFIED_ON]
                                };

                                users.Add(admin);
                            }
                        }
                    }
                }

                return users;
            }
        }

        public override string InsertRecord(Core.Db.Record record)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.Record.DOCUMENT_NAME + "("
                        + Record.COLUMN_NAME_NAME + ", "
                        + Record.COLUMN_NAME_DESCRIPTION + ", "
                        + Record.COLUMN_NAME_APPROVED + ", "
                        + Record.COLUMN_NAME_START_DATE + ", "
                        + Record.COLUMN_NAME_END_DATE + ", "
                        + Record.COLUMN_NAME_COMMENTS + ", "
                        + Record.COLUMN_NAME_MANAGER_COMMENTS + ", "
                        + Record.COLUMN_NAME_CREATED_BY + ", "
                        + Record.COLUMN_NAME_CREATED_ON + ", "
                        + Record.COLUMN_NAME_MODIFIED_BY + ", "
                        + Record.COLUMN_NAME_MODIFIED_ON + ", "
                        + Record.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Record.COLUMN_NAME_ASSIGNED_ON + ")"
                        + " VALUES("
                        + ":name, :description, :approved, :startDate, :endDate, "
                        + ":comments, :managerComments, :createdBy, :createdOn, "
                        + ":modifiedBy, :modifiedOn, :assignedTo, :assignedOn)"
                        + " RETURNING " + Record.COLUMN_NAME_ID + " INTO :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":name", record.Name ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":description", record.Description ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":approved", record.Approved ? 1 : 0));
                        _ = command.Parameters.Add(new OracleParameter(":startDate", OracleDbType.TimeStamp) { Value = record.StartDate == null ? (object)DBNull.Value : record.StartDate.Value });
                        _ = command.Parameters.Add(new OracleParameter(":endDate", OracleDbType.TimeStamp) { Value = record.EndDate == null ? (object)DBNull.Value : record.EndDate.Value });
                        _ = command.Parameters.Add(new OracleParameter(":comments", record.Comments ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":managerComments", record.ManagerComments ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":createdBy", int.Parse(record.CreatedBy)));
                        _ = command.Parameters.Add(new OracleParameter(":createdOn", OracleDbType.TimeStamp) { Value = DateTime.Now });
                        _ = command.Parameters.Add(new OracleParameter(":modifiedBy", string.IsNullOrEmpty(record.ModifiedBy) ? (object)DBNull.Value : int.Parse(record.ModifiedBy)));
                        _ = command.Parameters.Add(new OracleParameter(":modifiedOn", OracleDbType.TimeStamp) { Value = record.ModifiedOn == null ? (object)DBNull.Value : record.ModifiedOn.Value });
                        _ = command.Parameters.Add(new OracleParameter(":assignedTo", string.IsNullOrEmpty(record.AssignedTo) ? (object)DBNull.Value : int.Parse(record.AssignedTo)));
                        _ = command.Parameters.Add(new OracleParameter(":assignedOn", OracleDbType.TimeStamp) { Value = record.AssignedOn == null ? (object)DBNull.Value : record.AssignedOn.Value });
                        _ = command.Parameters.Add(new OracleParameter
                        {
                            ParameterName = ":id",
                            DbType = System.Data.DbType.Decimal,
                            Direction = System.Data.ParameterDirection.Output
                        });

                        _ = command.ExecuteNonQuery();

                        var id = Convert.ToInt64(command.Parameters[":id"].Value).ToString();

                        return id;
                    }
                }
            }
        }

        public override void UpdateRecord(string recordId, Core.Db.Record record)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.Record.DOCUMENT_NAME + " SET "
                        + Record.COLUMN_NAME_NAME + " = :name, "
                        + Record.COLUMN_NAME_DESCRIPTION + " = :description, "
                        + Record.COLUMN_NAME_APPROVED + " = :approved, "
                        + Record.COLUMN_NAME_START_DATE + " = :startDate, "
                        + Record.COLUMN_NAME_END_DATE + " = :endDate, "
                        + Record.COLUMN_NAME_COMMENTS + " = :comments, "
                        + Record.COLUMN_NAME_MANAGER_COMMENTS + " = :managerComments, "
                        + Record.COLUMN_NAME_CREATED_BY + " = :createdBy, "
                        + Record.COLUMN_NAME_MODIFIED_BY + " = :modifiedBy, "
                        + Record.COLUMN_NAME_MODIFIED_ON + " = :modifiedOn, "
                        + Record.COLUMN_NAME_ASSIGNED_TO + " = :assignedTo, "
                        + Record.COLUMN_NAME_ASSIGNED_ON + " = :assignedOn"
                        + " WHERE "
                        + Record.COLUMN_NAME_ID + " = :recordId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":name", record.Name ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":description", record.Description ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":approved", record.Approved ? 1 : 0));
                        _ = command.Parameters.Add(new OracleParameter(":startDate", OracleDbType.TimeStamp) { Value = record.StartDate == null ? (object)DBNull.Value : record.StartDate.Value });
                        _ = command.Parameters.Add(new OracleParameter(":endDate", OracleDbType.TimeStamp) { Value = record.EndDate == null ? (object)DBNull.Value : record.EndDate.Value });
                        _ = command.Parameters.Add(new OracleParameter(":comments", record.Comments ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":managerComments", record.ManagerComments ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":createdBy", int.Parse(record.CreatedBy)));
                        _ = command.Parameters.Add(new OracleParameter(":modifiedBy", string.IsNullOrEmpty(record.ModifiedBy) ? (object)DBNull.Value : int.Parse(record.ModifiedBy)));
                        _ = command.Parameters.Add(new OracleParameter(":modifiedOn", OracleDbType.TimeStamp) { Value = DateTime.Now });
                        _ = command.Parameters.Add(new OracleParameter(":assignedTo", string.IsNullOrEmpty(record.AssignedTo) ? (object)DBNull.Value : int.Parse(record.AssignedTo)));
                        _ = command.Parameters.Add(new OracleParameter(":assignedOn", OracleDbType.TimeStamp) { Value = record.AssignedOn == null ? (object)DBNull.Value : record.AssignedOn.Value });
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(recordId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteRecords(string[] recordIds)
        {
            lock (_padlock)
            {
                if (recordIds != null && recordIds.Length > 0)
                {
                    var parsedIds = ParseIds(recordIds, nameof(recordIds));

                    using (var conn = new OracleConnection(_connectionString))
                    {
                        conn.Open();

                        using (var command = new OracleCommand())
                        {
                            command.Connection = conn;
                            command.BindByName = true;
                            var inClause = AddIdParameters(command, parsedIds);
                            command.CommandText = "DELETE FROM " + Core.Db.Record.DOCUMENT_NAME
                                + " WHERE " + Record.COLUMN_NAME_ID + " IN " + inClause;
                            _ = command.ExecuteNonQuery();
                        }
                    }
                }
            }
        }

        public override Core.Db.Record GetRecord(string id)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Record.COLUMN_NAME_ID + ", "
                        + Record.COLUMN_NAME_NAME + ", "
                        + Record.COLUMN_NAME_DESCRIPTION + ", "
                        + Record.COLUMN_NAME_APPROVED + ", "
                        + Record.COLUMN_NAME_START_DATE + ", "
                        + Record.COLUMN_NAME_END_DATE + ", "
                        + Record.COLUMN_NAME_COMMENTS + ", "
                        + Record.COLUMN_NAME_MANAGER_COMMENTS + ", "
                        + Record.COLUMN_NAME_CREATED_BY + ", "
                        + Record.COLUMN_NAME_CREATED_ON + ", "
                        + Record.COLUMN_NAME_MODIFIED_BY + ", "
                        + Record.COLUMN_NAME_MODIFIED_ON + ", "
                        + Record.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Record.COLUMN_NAME_ASSIGNED_ON
                        + " FROM " + Core.Db.Record.DOCUMENT_NAME
                        + " WHERE " + Record.COLUMN_NAME_ID + " = :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":id", int.Parse(id)));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ID]),
                                    Name = reader[Record.COLUMN_NAME_NAME] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = reader[Record.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = ((short)reader[Record.COLUMN_NAME_APPROVED]) == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_START_DATE],
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_END_DATE],
                                    Comments = reader[Record.COLUMN_NAME_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = reader[Record.COLUMN_NAME_MANAGER_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = (DateTime)reader[Record.COLUMN_NAME_CREATED_ON],
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_MODIFIED_ON],
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_ASSIGNED_ON]
                                };

                                return record;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override IEnumerable<Core.Db.Record> GetRecords(string keyword)
        {
            lock (_padlock)
            {
                var records = new List<Record>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Record.COLUMN_NAME_ID + ", "
                        + Record.COLUMN_NAME_NAME + ", "
                        + Record.COLUMN_NAME_DESCRIPTION + ", "
                        + Record.COLUMN_NAME_APPROVED + ", "
                        + Record.COLUMN_NAME_START_DATE + ", "
                        + Record.COLUMN_NAME_END_DATE + ", "
                        + Record.COLUMN_NAME_COMMENTS + ", "
                        + Record.COLUMN_NAME_MANAGER_COMMENTS + ", "
                        + Record.COLUMN_NAME_CREATED_BY + ", "
                        + Record.COLUMN_NAME_CREATED_ON + ", "
                        + Record.COLUMN_NAME_MODIFIED_BY + ", "
                        + Record.COLUMN_NAME_MODIFIED_ON + ", "
                        + Record.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Record.COLUMN_NAME_ASSIGNED_ON
                        + " FROM " + Core.Db.Record.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + Record.COLUMN_NAME_NAME + ")" + " LIKE :keyword"
                        + " OR " + "LOWER(" + Record.COLUMN_NAME_DESCRIPTION + ")" + " LIKE :keyword"
                        + " ORDER BY " + Record.COLUMN_NAME_CREATED_ON + " DESC"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ID]),
                                    Name = reader[Record.COLUMN_NAME_NAME] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = reader[Record.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = ((short)reader[Record.COLUMN_NAME_APPROVED]) == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_START_DATE],
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_END_DATE],
                                    Comments = reader[Record.COLUMN_NAME_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = reader[Record.COLUMN_NAME_MANAGER_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = (DateTime)reader[Record.COLUMN_NAME_CREATED_ON],
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_MODIFIED_ON],
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_ASSIGNED_ON]
                                };

                                records.Add(record);
                            }
                        }
                    }
                }

                return records;
            }
        }

        public override IEnumerable<Core.Db.Record> GetRecordsCreatedBy(string createdBy)
        {
            lock (_padlock)
            {
                var records = new List<Record>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Record.COLUMN_NAME_ID + ", "
                        + Record.COLUMN_NAME_NAME + ", "
                        + Record.COLUMN_NAME_DESCRIPTION + ", "
                        + Record.COLUMN_NAME_APPROVED + ", "
                        + Record.COLUMN_NAME_START_DATE + ", "
                        + Record.COLUMN_NAME_END_DATE + ", "
                        + Record.COLUMN_NAME_COMMENTS + ", "
                        + Record.COLUMN_NAME_MANAGER_COMMENTS + ", "
                        + Record.COLUMN_NAME_CREATED_BY + ", "
                        + Record.COLUMN_NAME_CREATED_ON + ", "
                        + Record.COLUMN_NAME_MODIFIED_BY + ", "
                        + Record.COLUMN_NAME_MODIFIED_ON + ", "
                        + Record.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Record.COLUMN_NAME_ASSIGNED_ON
                        + " FROM " + Core.Db.Record.DOCUMENT_NAME
                        + " WHERE " + Record.COLUMN_NAME_CREATED_BY + " = :createdBy"
                        + " ORDER BY " + Record.COLUMN_NAME_NAME + " ASC"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":createdBy", int.Parse(createdBy)));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ID]),
                                    Name = reader[Record.COLUMN_NAME_NAME] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = reader[Record.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = ((short)reader[Record.COLUMN_NAME_APPROVED]) == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_START_DATE],
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_END_DATE],
                                    Comments = reader[Record.COLUMN_NAME_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = reader[Record.COLUMN_NAME_MANAGER_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = (DateTime)reader[Record.COLUMN_NAME_CREATED_ON],
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_MODIFIED_ON],
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_ASSIGNED_ON]
                                };

                                records.Add(record);
                            }
                        }
                    }
                }

                return records;
            }
        }

        public override IEnumerable<Core.Db.Record> GetRecordsCreatedByOrAssignedTo(string createdBy, string assingedTo, string keyword)
        {
            lock (_padlock)
            {
                var records = new List<Record>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Record.COLUMN_NAME_ID + ", "
                        + Record.COLUMN_NAME_NAME + ", "
                        + Record.COLUMN_NAME_DESCRIPTION + ", "
                        + Record.COLUMN_NAME_APPROVED + ", "
                        + Record.COLUMN_NAME_START_DATE + ", "
                        + Record.COLUMN_NAME_END_DATE + ", "
                        + Record.COLUMN_NAME_COMMENTS + ", "
                        + Record.COLUMN_NAME_MANAGER_COMMENTS + ", "
                        + Record.COLUMN_NAME_CREATED_BY + ", "
                        + Record.COLUMN_NAME_CREATED_ON + ", "
                        + Record.COLUMN_NAME_MODIFIED_BY + ", "
                        + Record.COLUMN_NAME_MODIFIED_ON + ", "
                        + Record.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Record.COLUMN_NAME_ASSIGNED_ON
                        + " FROM " + Core.Db.Record.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + Record.COLUMN_NAME_NAME + ")" + " LIKE :keyword"
                        + " OR " + "LOWER(" + Record.COLUMN_NAME_DESCRIPTION + ")" + " LIKE :keyword)"
                        + " AND (" + Record.COLUMN_NAME_CREATED_BY + " = :createdBy OR " + Record.COLUMN_NAME_ASSIGNED_TO + " = :assignedTo)"
                        + " ORDER BY " + Record.COLUMN_NAME_CREATED_ON + " DESC"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":createdBy", int.Parse(createdBy)));
                        _ = command.Parameters.Add(new OracleParameter(":assignedTo", int.Parse(assingedTo)));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ID]),
                                    Name = reader[Record.COLUMN_NAME_NAME] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = reader[Record.COLUMN_NAME_DESCRIPTION] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = ((short)reader[Record.COLUMN_NAME_APPROVED]) == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_START_DATE],
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_END_DATE],
                                    Comments = reader[Record.COLUMN_NAME_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = reader[Record.COLUMN_NAME_MANAGER_COMMENTS] == DBNull.Value ? null : (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = (DateTime)reader[Record.COLUMN_NAME_CREATED_ON],
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_MODIFIED_ON],
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : Convert.ToInt64((decimal)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)reader[Record.COLUMN_NAME_ASSIGNED_ON]
                                };

                                records.Add(record);
                            }
                        }
                    }
                }

                return records;
            }
        }

        public override string InsertVersion(Core.Db.Version version)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.Version.DOCUMENT_NAME + "("
                        + Version.COLUMN_NAME_RECORD_ID + ", "
                        + Version.COLUMN_NAME_FILE_PATH + ", "
                        + Version.COLUMN_NAME_CREATED_ON + ")"
                        + " VALUES(:recordId, :filePath, :createdOn)"
                        + " RETURNING " + Version.COLUMN_NAME_ID + " INTO :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(version.RecordId)));
                        _ = command.Parameters.Add(new OracleParameter(":filePath", version.FilePath ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":createdOn", OracleDbType.TimeStamp) { Value = DateTime.Now });
                        _ = command.Parameters.Add(new OracleParameter
                        {
                            ParameterName = ":id",
                            DbType = System.Data.DbType.Decimal,
                            Direction = System.Data.ParameterDirection.Output
                        });

                        _ = command.ExecuteNonQuery();

                        var id = Convert.ToInt64(command.Parameters[":id"].Value).ToString();

                        return id;
                    }
                }
            }
        }

        public override void UpdateVersion(string versionId, Core.Db.Version version)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.Version.DOCUMENT_NAME + " SET "
                        + Version.COLUMN_NAME_RECORD_ID + " = :recordId, "
                        + Version.COLUMN_NAME_FILE_PATH + " = :filePath"
                        + " WHERE "
                        + Version.COLUMN_NAME_ID + " = :versionId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(version.RecordId)));
                        _ = command.Parameters.Add(new OracleParameter(":filePath", version.FilePath ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":versionId", int.Parse(versionId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteVersions(string[] versionIds)
        {
            lock (_padlock)
            {
                if (versionIds != null && versionIds.Length > 0)
                {
                    var parsedIds = ParseIds(versionIds, nameof(versionIds));

                    using (var conn = new OracleConnection(_connectionString))
                    {
                        conn.Open();

                        using (var command = new OracleCommand())
                        {
                            command.Connection = conn;
                            command.BindByName = true;
                            var inClause = AddIdParameters(command, parsedIds);
                            command.CommandText = "DELETE FROM " + Core.Db.Version.DOCUMENT_NAME
                                + " WHERE " + Version.COLUMN_NAME_ID + " IN " + inClause;
                            _ = command.ExecuteNonQuery();
                        }
                    }
                }
            }
        }

        public override IEnumerable<Core.Db.Version> GetVersions(string recordId)
        {
            lock (_padlock)
            {
                var versions = new List<Version>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Version.COLUMN_NAME_ID + ", "
                        + Version.COLUMN_NAME_RECORD_ID + ", "
                        + Version.COLUMN_NAME_FILE_PATH + ", "
                        + Version.COLUMN_NAME_CREATED_ON
                        + " FROM " + Core.Db.Version.DOCUMENT_NAME
                        + " WHERE " + Version.COLUMN_NAME_RECORD_ID + " = :recordId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(recordId)));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var version = new Version
                                {
                                    Id = Convert.ToInt64((decimal)reader[Version.COLUMN_NAME_ID]),
                                    RecordId = Convert.ToInt64((decimal)reader[Version.COLUMN_NAME_RECORD_ID]).ToString(),
                                    FilePath = reader[Version.COLUMN_NAME_FILE_PATH] == DBNull.Value ? null : (string)reader[Version.COLUMN_NAME_FILE_PATH],
                                    CreatedOn = (DateTime)reader[Version.COLUMN_NAME_CREATED_ON]
                                };

                                versions.Add(version);
                            }
                        }
                    }
                }

                return versions;
            }
        }

        public override Core.Db.Version GetLatestVersion(string recordId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Version.COLUMN_NAME_ID + ", "
                        + Version.COLUMN_NAME_RECORD_ID + ", "
                        + Version.COLUMN_NAME_FILE_PATH + ", "
                        + Version.COLUMN_NAME_CREATED_ON
                        + " FROM " + Core.Db.Version.DOCUMENT_NAME
                        + " WHERE " + Version.COLUMN_NAME_RECORD_ID + " = :recordId"
                        + " ORDER BY " + Version.COLUMN_NAME_CREATED_ON + " DESC"
                        + " FETCH NEXT 1 ROWS ONLY", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(recordId)));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var version = new Version
                                {
                                    Id = Convert.ToInt64((decimal)reader[Version.COLUMN_NAME_ID]),
                                    RecordId = Convert.ToInt64((decimal)reader[Version.COLUMN_NAME_RECORD_ID]).ToString(),
                                    FilePath = reader[Version.COLUMN_NAME_FILE_PATH] == DBNull.Value ? null : (string)reader[Version.COLUMN_NAME_FILE_PATH],
                                    CreatedOn = (DateTime)reader[Version.COLUMN_NAME_CREATED_ON]
                                };

                                return version;
                            }
                        }
                    }
                }

                return null;
            }
        }

        public override string InsertNotification(Core.Db.Notification notification)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.Notification.DOCUMENT_NAME + "("
                        + Notification.COLUMN_NAME_ASSIGNED_BY + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_ON + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Notification.COLUMN_NAME_MESSAGE + ", "
                        + Notification.COLUMN_NAME_IS_READ + ")"
                        + " VALUES(:assignedBy, :assignedOn, :assignedTo, :message, :isRead)"
                        + " RETURNING " + Notification.COLUMN_NAME_ID + " INTO :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":assignedBy", !string.IsNullOrEmpty(notification.AssignedBy) ? (object)int.Parse(notification.AssignedBy) : DBNull.Value));
                        _ = command.Parameters.Add(new OracleParameter(":assignedOn", OracleDbType.TimeStamp) { Value = notification.AssignedOn });
                        _ = command.Parameters.Add(new OracleParameter(":assignedTo", !string.IsNullOrEmpty(notification.AssignedTo) ? (object)int.Parse(notification.AssignedTo) : DBNull.Value));
                        _ = command.Parameters.Add(new OracleParameter(":message", notification.Message ?? string.Empty));
                        _ = command.Parameters.Add(new OracleParameter(":isRead", notification.IsRead ? 1 : 0));
                        _ = command.Parameters.Add(new OracleParameter
                        {
                            ParameterName = ":id",
                            DbType = System.Data.DbType.Decimal,
                            Direction = System.Data.ParameterDirection.Output
                        });

                        _ = command.ExecuteNonQuery();

                        var id = Convert.ToInt64(command.Parameters[":id"].Value).ToString();

                        return id;
                    }
                }
            }
        }

        public override void MarkNotificationsAsRead(string[] notificationIds)
        {
            lock (_padlock)
            {
                if (notificationIds == null || notificationIds.Length == 0)
                {
                    return;
                }

                var parsedIds = ParseIds(notificationIds, nameof(notificationIds));

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand())
                    {
                        command.Connection = conn;
                        command.BindByName = true;
                        var inClause = AddIdParameters(command, parsedIds);
                        command.CommandText = "UPDATE " + Core.Db.Notification.DOCUMENT_NAME
                            + " SET " + Notification.COLUMN_NAME_IS_READ + " = 1"
                            + " WHERE " + Notification.COLUMN_NAME_ID + " IN " + inClause;
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void MarkNotificationsAsUnread(string[] notificationIds)
        {
            lock (_padlock)
            {
                if (notificationIds == null || notificationIds.Length == 0)
                {
                    return;
                }

                var parsedIds = ParseIds(notificationIds, nameof(notificationIds));

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand())
                    {
                        command.Connection = conn;
                        command.BindByName = true;
                        var inClause = AddIdParameters(command, parsedIds);
                        command.CommandText = "UPDATE " + Core.Db.Notification.DOCUMENT_NAME
                            + " SET " + Notification.COLUMN_NAME_IS_READ + " = 0"
                            + " WHERE " + Notification.COLUMN_NAME_ID + " IN " + inClause;
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteNotifications(string[] notificationIds)
        {
            lock (_padlock)
            {
                if (notificationIds != null && notificationIds.Length > 0)
                {
                    var parsedIds = ParseIds(notificationIds, nameof(notificationIds));

                    using (var conn = new OracleConnection(_connectionString))
                    {
                        conn.Open();

                        using (var command = new OracleCommand())
                        {
                            command.Connection = conn;
                            command.BindByName = true;
                            var inClause = AddIdParameters(command, parsedIds);
                            command.CommandText = "DELETE FROM " + Core.Db.Notification.DOCUMENT_NAME
                                + " WHERE " + Notification.COLUMN_NAME_ID + " IN " + inClause;
                            _ = command.ExecuteNonQuery();
                        }
                    }
                }
            }
        }

        public override IEnumerable<Core.Db.Notification> GetNotifications(string assignedTo, string keyword)
        {
            lock (_padlock)
            {
                var notifications = new List<Notification>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Notification.COLUMN_NAME_ID + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_BY + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_ON + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Notification.COLUMN_NAME_MESSAGE + ", "
                        + Notification.COLUMN_NAME_IS_READ
                        + " FROM " + Core.Db.Notification.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + Notification.COLUMN_NAME_MESSAGE + ")" + " LIKE :keyword"
                        + " AND " + Notification.COLUMN_NAME_ASSIGNED_TO + " = :assignedTo)"
                        + " ORDER BY " + Notification.COLUMN_NAME_ASSIGNED_ON + " DESC"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":keyword", "%" + (keyword ?? string.Empty).ToLower() + "%"));
                        _ = command.Parameters.Add(new OracleParameter(":assignedTo", int.Parse(assignedTo)));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var notification = new Notification
                                {
                                    Id = Convert.ToInt64((decimal)reader[Notification.COLUMN_NAME_ID]),
                                    AssignedBy = Convert.ToInt64((decimal)reader[Notification.COLUMN_NAME_ASSIGNED_BY]).ToString(),
                                    AssignedOn = (DateTime)reader[Notification.COLUMN_NAME_ASSIGNED_ON],
                                    AssignedTo = Convert.ToInt64((decimal)reader[Notification.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    Message = reader[Notification.COLUMN_NAME_MESSAGE] == DBNull.Value ? null : (string)reader[Notification.COLUMN_NAME_MESSAGE],
                                    IsRead = ((short)reader[Notification.COLUMN_NAME_IS_READ]) == 1
                                };

                                notifications.Add(notification);
                            }
                        }
                    }
                }

                return notifications;
            }
        }

        public override bool HasNotifications(string assignedTo)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.Notification.DOCUMENT_NAME
                        + " WHERE (" + Notification.COLUMN_NAME_ASSIGNED_TO + " = :assignedTo"
                        + " AND " + Notification.COLUMN_NAME_IS_READ + " = 0)"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":assignedTo", int.Parse(assignedTo)));
                        var count = Convert.ToInt64((decimal)command.ExecuteScalar());
                        var hasNotifications = count > 0;
                        return hasNotifications;
                    }
                }
            }
        }

        public override string InsertApprover(Core.Db.Approver approver)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("INSERT INTO " + Core.Db.Approver.DOCUMENT_NAME + "("
                        + Approver.COLUMN_NAME_USER_ID + ", "
                        + Approver.COLUMN_NAME_RECORD_ID + ", "
                        + Approver.COLUMN_NAME_APPROVED + ", "
                        + Approver.COLUMN_NAME_APPROVED_ON + ") VALUES(:userId, :recordId, :approved, :approvedOn) "
                        + "RETURNING " + Approver.COLUMN_NAME_ID + " INTO :id"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(approver.UserId)));
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(approver.RecordId)));
                        _ = command.Parameters.Add(new OracleParameter(":approved", approver.Approved ? 1 : 0));
                        _ = command.Parameters.Add(new OracleParameter(":approvedOn", OracleDbType.TimeStamp) { Value = approver.ApprovedOn == null ? (object)DBNull.Value : approver.ApprovedOn.Value });
                        _ = command.Parameters.Add(new OracleParameter
                        {
                            ParameterName = ":id",
                            DbType = System.Data.DbType.Decimal,
                            Direction = System.Data.ParameterDirection.Output
                        });

                        _ = command.ExecuteNonQuery();

                        var id = Convert.ToInt64(command.Parameters[":id"].Value).ToString();

                        return id;
                    }
                }
            }
        }

        public override void UpdateApprover(string approverId, Core.Db.Approver approver)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("UPDATE " + Core.Db.Approver.DOCUMENT_NAME + " SET "
                        + Approver.COLUMN_NAME_USER_ID + " = :userId, "
                        + Approver.COLUMN_NAME_RECORD_ID + " = :recordId, "
                        + Approver.COLUMN_NAME_APPROVED + " = :approved, "
                        + Approver.COLUMN_NAME_APPROVED_ON + " = :approvedOn"
                        + " WHERE "
                        + Approver.COLUMN_NAME_ID + " = :approverId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(approver.UserId)));
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(approver.RecordId)));
                        _ = command.Parameters.Add(new OracleParameter(":approved", approver.Approved ? 1 : 0));
                        _ = command.Parameters.Add(new OracleParameter(":approvedOn", OracleDbType.TimeStamp) { Value = approver.ApprovedOn == null ? (object)DBNull.Value : approver.ApprovedOn.Value });
                        _ = command.Parameters.Add(new OracleParameter(":approverId", int.Parse(approverId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteApproversByRecordId(string recordId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_RECORD_ID + " = :recordId", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(recordId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteApprovedApprovers(string recordId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_RECORD_ID + " = :recordId"
                        + " AND " + Approver.COLUMN_NAME_APPROVED + " = 1"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(recordId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteApproversByUserId(string userId)
        {
            lock (_padlock)
            {
                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("DELETE FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_USER_ID + " = :userId", conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":userId", int.Parse(userId)));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override IEnumerable<Core.Db.Approver> GetApprovers(string recordId)
        {
            lock (_padlock)
            {
                var approvers = new List<Approver>();

                using (var conn = new OracleConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new OracleCommand("SELECT "
                        + Approver.COLUMN_NAME_ID + ", "
                        + Approver.COLUMN_NAME_USER_ID + ", "
                        + Approver.COLUMN_NAME_RECORD_ID + ", "
                        + Approver.COLUMN_NAME_APPROVED + ", "
                        + Approver.COLUMN_NAME_APPROVED_ON
                        + " FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_RECORD_ID + " = :recordId"
                        , conn))
                    {
                        command.BindByName = true;
                        _ = command.Parameters.Add(new OracleParameter(":recordId", int.Parse(recordId)));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var approver = new Approver
                                {
                                    Id = Convert.ToInt64((decimal)reader[Approver.COLUMN_NAME_ID]),
                                    UserId = Convert.ToInt64((decimal)reader[Approver.COLUMN_NAME_USER_ID]).ToString(),
                                    RecordId = Convert.ToInt64((decimal)reader[Approver.COLUMN_NAME_RECORD_ID]).ToString(),
                                    Approved = (short)reader[Approver.COLUMN_NAME_APPROVED] == 1,
                                    ApprovedOn = reader[Approver.COLUMN_NAME_APPROVED_ON] == DBNull.Value ? null : (DateTime?)reader[Approver.COLUMN_NAME_APPROVED_ON]
                                };

                                approvers.Add(approver);
                            }
                        }
                    }
                }

                return approvers;
            }
        }

        public override void Dispose()
        {
        }
    }
}
