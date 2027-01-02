using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Text;

namespace Wexflow.Core.Db.SQLite
{
    public sealed class Db : Core.Db.Db
    {
        private static readonly object _padlock = new object();
        private const string DATE_TIME_FORMAT = "yyyy-MM-dd HH:mm:ss.fff";

        private static string _connectionString;

        public Db(string connectionString) : base(connectionString)
        {
            _connectionString = connectionString;

            var dataSource = string.Empty;

            var connectionStringParts = ConnectionString.Split(';');

            foreach (var part in connectionStringParts)
            {
                if (!string.IsNullOrEmpty(part.Trim()))
                {
                    var connPart = part.TrimStart(' ').TrimEnd(' ');
                    if (connPart.StartsWith("Data Source="))
                    {
                        dataSource = connPart.Replace("Data Source=", string.Empty);
                        break;
                    }
                }
            }

            var helper = new Helper(connectionString);
            Helper.CreateDatabaseIfNotExists(dataSource);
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

        private static long[] ParseIds(string[] ids, string paramName)
        {
            var parsedIds = new long[ids.Length];

            for (var i = 0; i < ids.Length; i++)
            {
                if (!long.TryParse(ids[i], out var parsed))
                {
                    throw new ArgumentException("Invalid id.", paramName);
                }

                parsedIds[i] = parsed;
            }

            return parsedIds;
        }

        private static string AddIdParameters(SQLiteCommand command, long[] ids)
        {
            var builder = new StringBuilder("(");

            for (var i = 0; i < ids.Length; i++)
            {
                var paramName = "@id" + i;
                _ = builder.Append(paramName);
                _ = i < ids.Length - 1 ? builder.Append(", ") : builder.Append(')');
                _ = command.Parameters.AddWithValue(paramName, ids[i]);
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

            using (var conn = new SQLiteConnection(_connectionString))
            {
                conn.Open();

                using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.StatusCount.DOCUMENT_NAME + "("
                    + StatusCount.COLUMN_NAME_PENDING_COUNT + ", "
                    + StatusCount.COLUMN_NAME_RUNNING_COUNT + ", "
                    + StatusCount.COLUMN_NAME_DONE_COUNT + ", "
                    + StatusCount.COLUMN_NAME_FAILED_COUNT + ", "
                    + StatusCount.COLUMN_NAME_WARNING_COUNT + ", "
                    + StatusCount.COLUMN_NAME_DISABLED_COUNT + ", "
                    + StatusCount.COLUMN_NAME_STOPPED_COUNT + ", "
                    + StatusCount.COLUMN_NAME_REJECTED_COUNT + ") VALUES("
                    + "@pendingCount, @runningCount, @doneCount, @failedCount, "
                    + "@warningCount, @disabledCount, @stoppedCount, @rejectedCount);"
                    , conn))
                {
                    _ = command.Parameters.AddWithValue("@pendingCount", statusCount.PendingCount);
                    _ = command.Parameters.AddWithValue("@runningCount", statusCount.RunningCount);
                    _ = command.Parameters.AddWithValue("@doneCount", statusCount.DoneCount);
                    _ = command.Parameters.AddWithValue("@failedCount", statusCount.FailedCount);
                    _ = command.Parameters.AddWithValue("@warningCount", statusCount.WarningCount);
                    _ = command.Parameters.AddWithValue("@disabledCount", statusCount.DisabledCount);
                    _ = command.Parameters.AddWithValue("@stoppedCount", statusCount.StoppedCount);
                    _ = command.Parameters.AddWithValue("@rejectedCount", statusCount.RejectedCount);
                    _ = command.ExecuteNonQuery();
                }
            }

            // Entries
            ClearEntries();

            // Insert admin user if it does not exist
            // Backward compatibility: update admin password from MD5/SHA256 hash to PBKDF2 of "wexflow2018"
            using (var conn = new SQLiteConnection(_connectionString))
            {
                conn.Open();

                using (var command = new SQLiteCommand("SELECT " +
                    User.COLUMN_NAME_ID + ", " +
                    User.COLUMN_NAME_PASSWORD +
                    " FROM " + Core.Db.User.DOCUMENT_NAME +
                    " WHERE " + User.COLUMN_NAME_USERNAME + " = @username;", conn))
                {
                    _ = command.Parameters.AddWithValue("@username", "admin");

                    using (var reader = command.ExecuteReader())
                    {
                        if (reader.Read())
                        {
                            var id = Convert.ToInt64(reader[User.COLUMN_NAME_ID]);
                            var password = reader[User.COLUMN_NAME_PASSWORD]?.ToString();

                            if (IsMd5(password) || IsSha256(password))
                            {
                                var hashedPassword = HashPassword("wexflow2018"); // Set to default password

                                reader.Close(); // Close reader before running UPDATE

                                using (var updateCmd = new SQLiteCommand("UPDATE " +
                                    Core.Db.User.DOCUMENT_NAME +
                                    " SET " + User.COLUMN_NAME_PASSWORD + " = @hashedPassword " +
                                    "WHERE " + User.COLUMN_NAME_ID + " = @id;", conn))
                                {
                                    _ = updateCmd.Parameters.AddWithValue("@hashedPassword", hashedPassword);
                                    _ = updateCmd.Parameters.AddWithValue("@id", id);
                                    _ = updateCmd.ExecuteNonQuery();
                                }
                            }
                        }
                        else
                        {
                            InsertDefaultUser();
                        }
                    }
                }
            }

        }

        public override bool CheckUserWorkflow(string userId, string workflowId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT COUNT(*) FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_USER_ID + " = @userId"
                        + " AND " + UserWorkflow.COLUMN_NAME_WORKFLOW_ID + " = @workflowId"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(userId));
                        _ = command.Parameters.AddWithValue("@workflowId", int.Parse(workflowId));
                        var count = (long)command.ExecuteScalar();

                        return count > 0;
                    }
                }
            }
        }

        public override void ClearEntries()
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.Entry.DOCUMENT_NAME + ";", conn))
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.StatusCount.DOCUMENT_NAME + ";", conn))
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_USERNAME + " = @username"
                        + " AND " + User.COLUMN_NAME_PASSWORD + " = @password"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@username", username ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@password", password ?? string.Empty);
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteUserWorkflowRelationsByUserId(string userId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_USER_ID + " = @userId;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(userId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteUserWorkflowRelationsByWorkflowId(string workflowDbId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_WORKFLOW_ID + " = @workflowDbId;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@workflowDbId", int.Parse(workflowDbId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteWorkflow(string id)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.Workflow.DOCUMENT_NAME
                        + " WHERE " + Workflow.COLUMN_NAME_ID + " = @id;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@id", int.Parse(id));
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand(conn))
                    {
                        var inClause = AddIdParameters(command, parsedIds);
                        command.CommandText = "DELETE FROM " + Core.Db.Workflow.DOCUMENT_NAME
                            + " WHERE " + Workflow.COLUMN_NAME_ID + " IN " + inClause + ";";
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + User.COLUMN_NAME_USERNAME + ")" + " LIKE @keyword"
                        + " AND " + User.COLUMN_NAME_USER_PROFILE + " = @userProfile)"
                        + " ORDER BY " + User.COLUMN_NAME_USERNAME + (uo == UserOrderBy.UsernameAscending ? " ASC" : " DESC")
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@userProfile", (int)UserProfile.Administrator);

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var admin = new User
                                {
                                    Id = (long)reader[User.COLUMN_NAME_ID],
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)(long)reader[User.COLUMN_NAME_USER_PROFILE],
                                    CreatedOn = DateTime.Parse((string)reader[User.COLUMN_NAME_CREATED_ON]),
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : DateTime.Parse((string)reader[User.COLUMN_NAME_MODIFIED_ON])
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + Entry.COLUMN_NAME_ID + ", "
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME + ";", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = (long)reader[Entry.COLUMN_NAME_ID],
                                    Name = (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[Entry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[Entry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[Entry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[Entry.COLUMN_NAME_WORKFLOW_ID],
                                    JobId = (string)reader[Entry.COLUMN_NAME_JOB_ID]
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

                using (var conn = new SQLiteConnection(_connectionString))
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
                        + " WHERE " + "(LOWER(" + Entry.COLUMN_NAME_NAME + ") LIKE @keyword"
                        + " OR " + "LOWER(" + Entry.COLUMN_NAME_DESCRIPTION + ") LIKE @keyword)"
                        + " AND (" + Entry.COLUMN_NAME_STATUS_DATE + " BETWEEN @from AND @to)"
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

                    _ = sqlBuilder.Append(" LIMIT @limit OFFSET @offset;");

                    using (var command = new SQLiteCommand(sqlBuilder.ToString(), conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@from", from.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@to", to.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@limit", entriesCount);
                        _ = command.Parameters.AddWithValue("@offset", (page - 1) * entriesCount);

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = (long)reader[Entry.COLUMN_NAME_ID],
                                    Name = (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[Entry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[Entry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[Entry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[Entry.COLUMN_NAME_WORKFLOW_ID],
                                    JobId = (string)reader[Entry.COLUMN_NAME_JOB_ID]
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + Entry.COLUMN_NAME_NAME + ") LIKE @keyword"
                        + " OR " + "LOWER(" + Entry.COLUMN_NAME_DESCRIPTION + ") LIKE @keyword)"
                        + " AND (" + Entry.COLUMN_NAME_STATUS_DATE + " BETWEEN @from AND @to);", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@from", from.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@to", to.ToString(DATE_TIME_FORMAT));
                        var count = (long)command.ExecuteScalar();

                        return count;
                    }
                }
            }
        }

        public override Core.Db.Entry GetEntry(int workflowId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + Entry.COLUMN_NAME_ID + ", "
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE " + Entry.COLUMN_NAME_WORKFLOW_ID + " = @workflowId"
                        + " ORDER BY " + Entry.COLUMN_NAME_STATUS_DATE + " DESC LIMIT 1;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@workflowId", workflowId);

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = (long)reader[Entry.COLUMN_NAME_ID],
                                    Name = (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[Entry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[Entry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[Entry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[Entry.COLUMN_NAME_WORKFLOW_ID],
                                    JobId = (string)reader[Entry.COLUMN_NAME_JOB_ID]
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + Entry.COLUMN_NAME_ID + ", "
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE (" + Entry.COLUMN_NAME_WORKFLOW_ID + " = @workflowId"
                        + " AND " + Entry.COLUMN_NAME_JOB_ID + " = @jobId);", conn))
                    {
                        _ = command.Parameters.AddWithValue("@workflowId", workflowId);
                        _ = command.Parameters.AddWithValue("@jobId", jobId.ToString());

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var entry = new Entry
                                {
                                    Id = (long)reader[Entry.COLUMN_NAME_ID],
                                    Name = (string)reader[Entry.COLUMN_NAME_NAME],
                                    Description = (string)reader[Entry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[Entry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[Entry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[Entry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[Entry.COLUMN_NAME_WORKFLOW_ID],
                                    JobId = (string)reader[Entry.COLUMN_NAME_JOB_ID]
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + Entry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " ORDER BY " + Entry.COLUMN_NAME_STATUS_DATE + " DESC LIMIT 1;", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusDate = DateTime.Parse((string)reader[Entry.COLUMN_NAME_STATUS_DATE]);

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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + Entry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " ORDER BY " + Entry.COLUMN_NAME_STATUS_DATE + " ASC LIMIT 1;", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusDate = DateTime.Parse((string)reader[Entry.COLUMN_NAME_STATUS_DATE]);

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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + HistoryEntry.COLUMN_NAME_ID + ", "
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME + ";", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new HistoryEntry
                                {
                                    Id = (long)reader[HistoryEntry.COLUMN_NAME_ID],
                                    Name = (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                    Description = (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[HistoryEntry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]
                                };

                                entries.Add(entry);
                            }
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + HistoryEntry.COLUMN_NAME_ID + ", "
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE @keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE @keyword;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new HistoryEntry
                                {
                                    Id = (long)reader[HistoryEntry.COLUMN_NAME_ID],
                                    Name = (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                    Description = (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[HistoryEntry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + HistoryEntry.COLUMN_NAME_ID + ", "
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE @keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE @keyword"
                        + " LIMIT @limit OFFSET @offset;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@limit", entriesCount);
                        _ = command.Parameters.AddWithValue("@offset", (page - 1) * entriesCount);

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new HistoryEntry
                                {
                                    Id = (long)reader[HistoryEntry.COLUMN_NAME_ID],
                                    Name = (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                    Description = (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[HistoryEntry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]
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

                using (var conn = new SQLiteConnection(_connectionString))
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
                        + " WHERE " + "(LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE @keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE @keyword)"
                        + " AND (" + HistoryEntry.COLUMN_NAME_STATUS_DATE + " BETWEEN @from AND @to)"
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

                    _ = sqlBuilder.Append(" LIMIT @limit OFFSET @offset;");

                    using (var command = new SQLiteCommand(sqlBuilder.ToString(), conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@from", from.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@to", to.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@limit", entriesCount);
                        _ = command.Parameters.AddWithValue("@offset", (page - 1) * entriesCount);

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var entry = new HistoryEntry
                                {
                                    Id = (long)reader[HistoryEntry.COLUMN_NAME_ID],
                                    Name = (string)reader[HistoryEntry.COLUMN_NAME_NAME],
                                    Description = (string)reader[HistoryEntry.COLUMN_NAME_DESCRIPTION],
                                    LaunchType = (LaunchType)(long)reader[HistoryEntry.COLUMN_NAME_LAUNCH_TYPE],
                                    Status = (Status)(long)reader[HistoryEntry.COLUMN_NAME_STATUS],
                                    StatusDate = DateTime.Parse((string)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE]),
                                    WorkflowId = (int)(long)reader[HistoryEntry.COLUMN_NAME_WORKFLOW_ID]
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE @keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE @keyword;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        var count = (long)command.ExecuteScalar();

                        return count;
                    }
                }
            }
        }

        public override long GetHistoryEntriesCount(string keyword, DateTime from, DateTime to)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + HistoryEntry.COLUMN_NAME_NAME + ") LIKE @keyword"
                        + " OR " + "LOWER(" + HistoryEntry.COLUMN_NAME_DESCRIPTION + ") LIKE @keyword)"
                        + " AND (" + HistoryEntry.COLUMN_NAME_STATUS_DATE + " BETWEEN @from AND @to);", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@from", from.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@to", to.ToString(DATE_TIME_FORMAT));
                        var count = (long)command.ExecuteScalar();

                        return count;
                    }
                }
            }
        }

        public override DateTime GetHistoryEntryStatusDateMax()
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + HistoryEntry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " ORDER BY " + HistoryEntry.COLUMN_NAME_STATUS_DATE + " DESC LIMIT 1;", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusDate = DateTime.Parse((string)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE]);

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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + HistoryEntry.COLUMN_NAME_STATUS_DATE
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " ORDER BY " + HistoryEntry.COLUMN_NAME_STATUS_DATE + " ASC LIMIT 1;", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusDate = DateTime.Parse((string)reader[HistoryEntry.COLUMN_NAME_STATUS_DATE]);

                                return statusDate;
                            }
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + User.COLUMN_NAME_PASSWORD
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_USERNAME + " = @username"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@username", username ?? string.Empty);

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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + StatusCount.COLUMN_NAME_ID + ", "
                        + StatusCount.COLUMN_NAME_PENDING_COUNT + ", "
                        + StatusCount.COLUMN_NAME_RUNNING_COUNT + ", "
                        + StatusCount.COLUMN_NAME_DONE_COUNT + ", "
                        + StatusCount.COLUMN_NAME_FAILED_COUNT + ", "
                        + StatusCount.COLUMN_NAME_WARNING_COUNT + ", "
                        + StatusCount.COLUMN_NAME_DISABLED_COUNT + ", "
                        + StatusCount.COLUMN_NAME_STOPPED_COUNT + ", "
                        + StatusCount.COLUMN_NAME_REJECTED_COUNT
                        + " FROM " + Core.Db.StatusCount.DOCUMENT_NAME
                        + ";", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var statusCount = new StatusCount
                                {
                                    Id = (long)reader[StatusCount.COLUMN_NAME_ID],
                                    PendingCount = (int)(long)reader[StatusCount.COLUMN_NAME_PENDING_COUNT],
                                    RunningCount = (int)(long)reader[StatusCount.COLUMN_NAME_RUNNING_COUNT],
                                    DoneCount = (int)(long)reader[StatusCount.COLUMN_NAME_DONE_COUNT],
                                    FailedCount = (int)(long)reader[StatusCount.COLUMN_NAME_FAILED_COUNT],
                                    WarningCount = (int)(long)reader[StatusCount.COLUMN_NAME_WARNING_COUNT],
                                    DisabledCount = (int)(long)reader[StatusCount.COLUMN_NAME_DISABLED_COUNT],
                                    StoppedCount = (int)(long)reader[StatusCount.COLUMN_NAME_STOPPED_COUNT],
                                    RejectedCount = (int)(long)reader[StatusCount.COLUMN_NAME_REJECTED_COUNT]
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_USERNAME + " = @username"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@username", username ?? string.Empty);

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var user = new User
                                {
                                    Id = (long)reader[User.COLUMN_NAME_ID],
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)(long)reader[User.COLUMN_NAME_USER_PROFILE],
                                    CreatedOn = DateTime.Parse((string)reader[User.COLUMN_NAME_CREATED_ON]),
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : DateTime.Parse((string)reader[User.COLUMN_NAME_MODIFIED_ON])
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + User.COLUMN_NAME_ID + " = @userId"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(userId));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var user = new User
                                {
                                    Id = (long)reader[User.COLUMN_NAME_ID],
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)(long)reader[User.COLUMN_NAME_USER_PROFILE],
                                    CreatedOn = DateTime.Parse((string)reader[User.COLUMN_NAME_CREATED_ON]),
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : DateTime.Parse((string)reader[User.COLUMN_NAME_MODIFIED_ON])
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + ";", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var user = new User
                                {
                                    Id = (long)reader[User.COLUMN_NAME_ID],
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)(long)reader[User.COLUMN_NAME_USER_PROFILE],
                                    CreatedOn = DateTime.Parse((string)reader[User.COLUMN_NAME_CREATED_ON]),
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : DateTime.Parse((string)reader[User.COLUMN_NAME_MODIFIED_ON])
                                };

                                users.Add(user);
                            }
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE " + "LOWER(" + User.COLUMN_NAME_USERNAME + ")" + " LIKE @keyword"
                        + " ORDER BY " + User.COLUMN_NAME_USERNAME + (uo == UserOrderBy.UsernameAscending ? " ASC" : " DESC")
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var user = new User
                                {
                                    Id = (long)reader[User.COLUMN_NAME_ID],
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)(long)reader[User.COLUMN_NAME_USER_PROFILE],
                                    CreatedOn = DateTime.Parse((string)reader[User.COLUMN_NAME_CREATED_ON]),
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : DateTime.Parse((string)reader[User.COLUMN_NAME_MODIFIED_ON])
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + UserWorkflow.COLUMN_NAME_ID + ", "
                        + UserWorkflow.COLUMN_NAME_USER_ID + ", "
                        + UserWorkflow.COLUMN_NAME_WORKFLOW_ID
                        + " FROM " + Core.Db.UserWorkflow.DOCUMENT_NAME
                        + " WHERE " + UserWorkflow.COLUMN_NAME_USER_ID + " = @userId"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(userId));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var workflowId = (long)reader[UserWorkflow.COLUMN_NAME_WORKFLOW_ID];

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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + Workflow.COLUMN_NAME_ID + ", "
                        + Workflow.COLUMN_NAME_XML
                        + " FROM " + Core.Db.Workflow.DOCUMENT_NAME
                        + " WHERE " + Workflow.COLUMN_NAME_ID + " = @id;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@id", int.Parse(id));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var workflow = new Workflow
                                {
                                    Id = (long)reader[Workflow.COLUMN_NAME_ID],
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + Workflow.COLUMN_NAME_ID + ", "
                        + Workflow.COLUMN_NAME_XML
                        + " FROM " + Core.Db.Workflow.DOCUMENT_NAME + ";", conn))
                    {
                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var workflow = new Workflow
                                {
                                    Id = (long)reader[Workflow.COLUMN_NAME_ID],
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.StatusCount.DOCUMENT_NAME + " SET " + statusCountColumnName + " = " + statusCountColumnName + " + 1;", conn))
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.StatusCount.DOCUMENT_NAME + " SET " + statusCountColumnName + " = " + statusCountColumnName + " - 1;", conn))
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.Entry.DOCUMENT_NAME + "("
                        + Entry.COLUMN_NAME_NAME + ", "
                        + Entry.COLUMN_NAME_DESCRIPTION + ", "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + Entry.COLUMN_NAME_STATUS_DATE + ", "
                        + Entry.COLUMN_NAME_STATUS + ", "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + Entry.COLUMN_NAME_JOB_ID + ", "
                        + Entry.COLUMN_NAME_LOGS + ") VALUES("
                        + "@name, @description, @launchType, @statusDate, "
                        + "@status, @workflowId, @jobId, @logs);"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@name", entry.Name ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@description", entry.Description ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@launchType", (int)entry.LaunchType);
                        _ = command.Parameters.AddWithValue("@statusDate", entry.StatusDate.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@status", (int)entry.Status);
                        _ = command.Parameters.AddWithValue("@workflowId", entry.WorkflowId);
                        _ = command.Parameters.AddWithValue("@jobId", entry.JobId ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@logs", entry.Logs ?? string.Empty);
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void InsertHistoryEntry(Core.Db.HistoryEntry entry)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.HistoryEntry.DOCUMENT_NAME + "("
                        + HistoryEntry.COLUMN_NAME_NAME + ", "
                        + HistoryEntry.COLUMN_NAME_DESCRIPTION + ", "
                        + HistoryEntry.COLUMN_NAME_LAUNCH_TYPE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS_DATE + ", "
                        + HistoryEntry.COLUMN_NAME_STATUS + ", "
                        + HistoryEntry.COLUMN_NAME_WORKFLOW_ID + ", "
                        + HistoryEntry.COLUMN_NAME_LOGS + ") VALUES("
                        + "@name, @description, @launchType, @statusDate, "
                        + "@status, @workflowId, @logs);"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@name", entry.Name ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@description", entry.Description ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@launchType", (int)entry.LaunchType);
                        _ = command.Parameters.AddWithValue("@statusDate", entry.StatusDate.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@status", (int)entry.Status);
                        _ = command.Parameters.AddWithValue("@workflowId", entry.WorkflowId);
                        _ = command.Parameters.AddWithValue("@logs", entry.Logs ?? string.Empty);
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void InsertUser(Core.Db.User user)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.User.DOCUMENT_NAME + "("
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON + ") VALUES("
                        + "@username, @password, @userProfile, @email, @createdOn, @modifiedOn);"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@username", user.Username ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@password", user.Password ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@userProfile", (int)user.UserProfile);
                        _ = command.Parameters.AddWithValue("@email", user.Email ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@createdOn", DateTime.Now.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@modifiedOn", user.ModifiedOn == DateTime.MinValue ? (object)DBNull.Value : user.ModifiedOn.ToString(DATE_TIME_FORMAT));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void InsertUserWorkflowRelation(Core.Db.UserWorkflow userWorkflow)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.UserWorkflow.DOCUMENT_NAME + "("
                        + UserWorkflow.COLUMN_NAME_USER_ID + ", "
                        + UserWorkflow.COLUMN_NAME_WORKFLOW_ID + ") VALUES(@userId, @workflowId);"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(userWorkflow.UserId));
                        _ = command.Parameters.AddWithValue("@workflowId", int.Parse(userWorkflow.WorkflowId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override string InsertWorkflow(Core.Db.Workflow workflow)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.Workflow.DOCUMENT_NAME + "("
                        + Workflow.COLUMN_NAME_XML + ") VALUES(@xml); SELECT last_insert_rowid();"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@xml", workflow.Xml ?? string.Empty);
                        var id = (long)command.ExecuteScalar();

                        return id.ToString();
                    }
                }
            }
        }

        public override void UpdateEntry(string id, Core.Db.Entry entry)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.Entry.DOCUMENT_NAME + " SET "
                        + Entry.COLUMN_NAME_NAME + " = @name, "
                        + Entry.COLUMN_NAME_DESCRIPTION + " = @description, "
                        + Entry.COLUMN_NAME_LAUNCH_TYPE + " = @launchType, "
                        + Entry.COLUMN_NAME_STATUS_DATE + " = @statusDate, "
                        + Entry.COLUMN_NAME_STATUS + " = @status, "
                        + Entry.COLUMN_NAME_WORKFLOW_ID + " = @workflowId, "
                        + Entry.COLUMN_NAME_JOB_ID + " = @jobId, "
                        + Entry.COLUMN_NAME_LOGS + " = @logs"
                        + " WHERE "
                        + Entry.COLUMN_NAME_ID + " = @id;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@name", entry.Name ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@description", entry.Description ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@launchType", (int)entry.LaunchType);
                        _ = command.Parameters.AddWithValue("@statusDate", entry.StatusDate.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@status", (int)entry.Status);
                        _ = command.Parameters.AddWithValue("@workflowId", entry.WorkflowId);
                        _ = command.Parameters.AddWithValue("@jobId", entry.JobId ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@logs", entry.Logs ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@id", int.Parse(id));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdatePassword(string username, string password)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.User.DOCUMENT_NAME + " SET "
                        + User.COLUMN_NAME_PASSWORD + " = @password"
                        + " WHERE "
                        + User.COLUMN_NAME_USERNAME + " = @username;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@password", password ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@username", username ?? string.Empty);
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdateUser(string id, Core.Db.User user)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.User.DOCUMENT_NAME + " SET "
                        + User.COLUMN_NAME_USERNAME + " = @username, "
                        + User.COLUMN_NAME_PASSWORD + " = @password, "
                        + User.COLUMN_NAME_USER_PROFILE + " = @userProfile, "
                        + User.COLUMN_NAME_EMAIL + " = @email, "
                        + User.COLUMN_NAME_CREATED_ON + " = @createdOn, "
                        + User.COLUMN_NAME_MODIFIED_ON + " = @modifiedOn"
                        + " WHERE "
                        + User.COLUMN_NAME_ID + " = @id;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@username", user.Username ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@password", user.Password ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@userProfile", (int)user.UserProfile);
                        _ = command.Parameters.AddWithValue("@email", user.Email ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@createdOn", user.CreatedOn.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@modifiedOn", DateTime.Now.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@id", int.Parse(id));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdateUsernameAndEmailAndUserProfile(string userId, string username, string email, UserProfile up)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.User.DOCUMENT_NAME + " SET "
                        + User.COLUMN_NAME_USERNAME + " = @username, "
                        + User.COLUMN_NAME_USER_PROFILE + " = @userProfile, "
                        + User.COLUMN_NAME_EMAIL + " = @email, "
                        + User.COLUMN_NAME_MODIFIED_ON + " = @modifiedOn"
                        + " WHERE "
                        + User.COLUMN_NAME_ID + " = @userId;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@username", username ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@userProfile", (int)up);
                        _ = command.Parameters.AddWithValue("@email", email ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@modifiedOn", DateTime.Now.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(userId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void UpdateWorkflow(string dbId, Core.Db.Workflow workflow)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.Workflow.DOCUMENT_NAME + " SET "
                        + Workflow.COLUMN_NAME_XML + " = @xml"
                        + " WHERE "
                        + User.COLUMN_NAME_ID + " = @id;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@xml", workflow.Xml ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@id", int.Parse(dbId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override string GetEntryLogs(string entryId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + Entry.COLUMN_NAME_LOGS
                        + " FROM " + Core.Db.Entry.DOCUMENT_NAME
                        + " WHERE "
                        + Entry.COLUMN_NAME_ID + " = @entryId;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@entryId", int.Parse(entryId));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var logs = (string)reader[Entry.COLUMN_NAME_LOGS];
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT " + HistoryEntry.COLUMN_NAME_LOGS
                        + " FROM " + Core.Db.HistoryEntry.DOCUMENT_NAME
                        + " WHERE "
                        + HistoryEntry.COLUMN_NAME_ID + " = @entryId;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@entryId", int.Parse(entryId));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var logs = (string)reader[HistoryEntry.COLUMN_NAME_LOGS];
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + User.COLUMN_NAME_ID + ", "
                        + User.COLUMN_NAME_USERNAME + ", "
                        + User.COLUMN_NAME_PASSWORD + ", "
                        + User.COLUMN_NAME_EMAIL + ", "
                        + User.COLUMN_NAME_USER_PROFILE + ", "
                        + User.COLUMN_NAME_CREATED_ON + ", "
                        + User.COLUMN_NAME_MODIFIED_ON
                        + " FROM " + Core.Db.User.DOCUMENT_NAME
                        + " WHERE (" + User.COLUMN_NAME_USER_PROFILE + " = @superAdmin"
                        + " OR " + User.COLUMN_NAME_USER_PROFILE + " = @admin)"
                        + " ORDER BY " + User.COLUMN_NAME_USERNAME
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@superAdmin", (int)UserProfile.SuperAdministrator);
                        _ = command.Parameters.AddWithValue("@admin", (int)UserProfile.Administrator);

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var admin = new User
                                {
                                    Id = (long)reader[User.COLUMN_NAME_ID],
                                    Username = (string)reader[User.COLUMN_NAME_USERNAME],
                                    Password = (string)reader[User.COLUMN_NAME_PASSWORD],
                                    Email = (string)reader[User.COLUMN_NAME_EMAIL],
                                    UserProfile = (UserProfile)(long)reader[User.COLUMN_NAME_USER_PROFILE],
                                    CreatedOn = DateTime.Parse((string)reader[User.COLUMN_NAME_CREATED_ON]),
                                    ModifiedOn = reader[User.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? DateTime.MinValue : DateTime.Parse((string)reader[User.COLUMN_NAME_MODIFIED_ON])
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.Record.DOCUMENT_NAME + "("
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
                        + "@name, @description, @approved, @startDate, @endDate, "
                        + "@comments, @managerComments, @createdBy, @createdOn, "
                        + "@modifiedBy, @modifiedOn, @assignedTo, @assignedOn);"
                        + " SELECT last_insert_rowid();"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@name", record.Name ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@description", record.Description ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@approved", record.Approved ? 1 : 0);
                        _ = command.Parameters.AddWithValue("@startDate", record.StartDate == null ? (object)DBNull.Value : record.StartDate.Value.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@endDate", record.EndDate == null ? (object)DBNull.Value : record.EndDate.Value.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@comments", record.Comments ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@managerComments", record.ManagerComments ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@createdBy", int.Parse(record.CreatedBy));
                        _ = command.Parameters.AddWithValue("@createdOn", DateTime.Now.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@modifiedBy", string.IsNullOrEmpty(record.ModifiedBy) ? (object)DBNull.Value : int.Parse(record.ModifiedBy));
                        _ = command.Parameters.AddWithValue("@modifiedOn", record.ModifiedOn == null ? (object)DBNull.Value : record.ModifiedOn.Value.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@assignedTo", string.IsNullOrEmpty(record.AssignedTo) ? (object)DBNull.Value : int.Parse(record.AssignedTo));
                        _ = command.Parameters.AddWithValue("@assignedOn", record.AssignedOn == null ? (object)DBNull.Value : record.AssignedOn.Value.ToString(DATE_TIME_FORMAT));

                        var id = (long)command.ExecuteScalar();
                        return id.ToString();
                    }
                }
            }
        }

        public override void UpdateRecord(string recordId, Core.Db.Record record)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.Record.DOCUMENT_NAME + " SET "
                        + Record.COLUMN_NAME_NAME + " = @name, "
                        + Record.COLUMN_NAME_DESCRIPTION + " = @description, "
                        + Record.COLUMN_NAME_APPROVED + " = @approved, "
                        + Record.COLUMN_NAME_START_DATE + " = @startDate, "
                        + Record.COLUMN_NAME_END_DATE + " = @endDate, "
                        + Record.COLUMN_NAME_COMMENTS + " = @comments, "
                        + Record.COLUMN_NAME_MANAGER_COMMENTS + " = @managerComments, "
                        + Record.COLUMN_NAME_CREATED_BY + " = @createdBy, "
                        + Record.COLUMN_NAME_MODIFIED_BY + " = @modifiedBy, "
                        + Record.COLUMN_NAME_MODIFIED_ON + " = @modifiedOn, "
                        + Record.COLUMN_NAME_ASSIGNED_TO + " = @assignedTo, "
                        + Record.COLUMN_NAME_ASSIGNED_ON + " = @assignedOn"
                        + " WHERE "
                        + Record.COLUMN_NAME_ID + " = @recordId;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@name", record.Name ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@description", record.Description ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@approved", record.Approved ? 1 : 0);
                        _ = command.Parameters.AddWithValue("@startDate", record.StartDate == null ? (object)DBNull.Value : record.StartDate.Value.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@endDate", record.EndDate == null ? (object)DBNull.Value : record.EndDate.Value.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@comments", record.Comments ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@managerComments", record.ManagerComments ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@createdBy", int.Parse(record.CreatedBy));
                        _ = command.Parameters.AddWithValue("@modifiedBy", string.IsNullOrEmpty(record.ModifiedBy) ? (object)DBNull.Value : int.Parse(record.ModifiedBy));
                        _ = command.Parameters.AddWithValue("@modifiedOn", DateTime.Now.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@assignedTo", string.IsNullOrEmpty(record.AssignedTo) ? (object)DBNull.Value : int.Parse(record.AssignedTo));
                        _ = command.Parameters.AddWithValue("@assignedOn", record.AssignedOn == null ? (object)DBNull.Value : record.AssignedOn.Value.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(recordId));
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

                    using (var conn = new SQLiteConnection(_connectionString))
                    {
                        conn.Open();

                        using (var command = new SQLiteCommand(conn))
                        {
                            var inClause = AddIdParameters(command, parsedIds);
                            command.CommandText = "DELETE FROM " + Core.Db.Record.DOCUMENT_NAME
                                + " WHERE " + Record.COLUMN_NAME_ID + " IN " + inClause + ";";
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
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
                        + " WHERE " + Record.COLUMN_NAME_ID + " = @id"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@id", int.Parse(id));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = (long)reader[Record.COLUMN_NAME_ID],
                                    Name = (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = (long)reader[Record.COLUMN_NAME_APPROVED] == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_START_DATE]),
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_END_DATE]),
                                    Comments = (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = ((long)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = DateTime.Parse((string)reader[Record.COLUMN_NAME_CREATED_ON]),
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_MODIFIED_ON]),
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_ASSIGNED_ON])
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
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
                        + " WHERE " + "LOWER(" + Record.COLUMN_NAME_NAME + ")" + " LIKE @keyword"
                        + " OR " + "LOWER(" + Record.COLUMN_NAME_DESCRIPTION + ")" + " LIKE @keyword"
                        + " ORDER BY " + Record.COLUMN_NAME_CREATED_ON + " DESC"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = (long)reader[Record.COLUMN_NAME_ID],
                                    Name = (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = (long)reader[Record.COLUMN_NAME_APPROVED] == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_START_DATE]),
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_END_DATE]),
                                    Comments = (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = ((long)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = DateTime.Parse((string)reader[Record.COLUMN_NAME_CREATED_ON]),
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_MODIFIED_ON]),
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_ASSIGNED_ON])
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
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
                        + " WHERE " + Record.COLUMN_NAME_CREATED_BY + " = @createdBy"
                        + " ORDER BY " + Record.COLUMN_NAME_NAME + " ASC"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@createdBy", int.Parse(createdBy));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = (long)reader[Record.COLUMN_NAME_ID],
                                    Name = (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = (long)reader[Record.COLUMN_NAME_APPROVED] == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_START_DATE]),
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_END_DATE]),
                                    Comments = (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = ((long)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = DateTime.Parse((string)reader[Record.COLUMN_NAME_CREATED_ON]),
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_MODIFIED_ON]),
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_ASSIGNED_ON])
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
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
                        + " WHERE " + "(LOWER(" + Record.COLUMN_NAME_NAME + ")" + " LIKE @keyword"
                        + " OR " + "LOWER(" + Record.COLUMN_NAME_DESCRIPTION + ")" + " LIKE @keyword)"
                        + " AND (" + Record.COLUMN_NAME_CREATED_BY + " = @createdBy OR " + Record.COLUMN_NAME_ASSIGNED_TO + " = @assignedTo)"
                        + " ORDER BY " + Record.COLUMN_NAME_CREATED_ON + " DESC"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@createdBy", int.Parse(createdBy));
                        _ = command.Parameters.AddWithValue("@assignedTo", int.Parse(assingedTo));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var record = new Record
                                {
                                    Id = (long)reader[Record.COLUMN_NAME_ID],
                                    Name = (string)reader[Record.COLUMN_NAME_NAME],
                                    Description = (string)reader[Record.COLUMN_NAME_DESCRIPTION],
                                    Approved = (long)reader[Record.COLUMN_NAME_APPROVED] == 1,
                                    StartDate = reader[Record.COLUMN_NAME_START_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_START_DATE]),
                                    EndDate = reader[Record.COLUMN_NAME_END_DATE] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_END_DATE]),
                                    Comments = (string)reader[Record.COLUMN_NAME_COMMENTS],
                                    ManagerComments = (string)reader[Record.COLUMN_NAME_MANAGER_COMMENTS],
                                    CreatedBy = ((long)reader[Record.COLUMN_NAME_CREATED_BY]).ToString(),
                                    CreatedOn = DateTime.Parse((string)reader[Record.COLUMN_NAME_CREATED_ON]),
                                    ModifiedBy = reader[Record.COLUMN_NAME_MODIFIED_BY] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_MODIFIED_BY]).ToString(),
                                    ModifiedOn = reader[Record.COLUMN_NAME_MODIFIED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_MODIFIED_ON]),
                                    AssignedTo = reader[Record.COLUMN_NAME_ASSIGNED_TO] == DBNull.Value ? string.Empty : ((long)reader[Record.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    AssignedOn = reader[Record.COLUMN_NAME_ASSIGNED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Record.COLUMN_NAME_ASSIGNED_ON])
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.Version.DOCUMENT_NAME + "("
                        + Version.COLUMN_NAME_RECORD_ID + ", "
                        + Version.COLUMN_NAME_FILE_PATH + ", "
                        + Version.COLUMN_NAME_CREATED_ON + ")"
                        + " VALUES(@recordId, @filePath, @createdOn);"
                        + " SELECT last_insert_rowid();"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(version.RecordId));
                        _ = command.Parameters.AddWithValue("@filePath", version.FilePath ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@createdOn", DateTime.Now.ToString(DATE_TIME_FORMAT));

                        var id = (long)command.ExecuteScalar();
                        return id.ToString();
                    }
                }
            }
        }

        public override void UpdateVersion(string versionId, Core.Db.Version version)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.Version.DOCUMENT_NAME + " SET "
                        + Version.COLUMN_NAME_RECORD_ID + " = @recordId, "
                        + Version.COLUMN_NAME_FILE_PATH + " = @filePath"
                        + " WHERE "
                        + Version.COLUMN_NAME_ID + " = @versionId;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(version.RecordId));
                        _ = command.Parameters.AddWithValue("@filePath", version.FilePath ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@versionId", int.Parse(versionId));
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

                    using (var conn = new SQLiteConnection(_connectionString))
                    {
                        conn.Open();

                        using (var command = new SQLiteCommand(conn))
                        {
                            var inClause = AddIdParameters(command, parsedIds);
                            command.CommandText = "DELETE FROM " + Core.Db.Version.DOCUMENT_NAME
                                + " WHERE " + Version.COLUMN_NAME_ID + " IN " + inClause + ";";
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + Version.COLUMN_NAME_ID + ", "
                        + Version.COLUMN_NAME_RECORD_ID + ", "
                        + Version.COLUMN_NAME_FILE_PATH + ", "
                        + Version.COLUMN_NAME_CREATED_ON
                        + " FROM " + Core.Db.Version.DOCUMENT_NAME
                        + " WHERE " + Version.COLUMN_NAME_RECORD_ID + " = @recordId"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(recordId));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var version = new Version
                                {
                                    Id = (long)reader[Version.COLUMN_NAME_ID],
                                    RecordId = ((long)reader[Version.COLUMN_NAME_RECORD_ID]).ToString(),
                                    FilePath = (string)reader[Version.COLUMN_NAME_FILE_PATH],
                                    CreatedOn = DateTime.Parse((string)reader[Version.COLUMN_NAME_CREATED_ON])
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + Version.COLUMN_NAME_ID + ", "
                        + Version.COLUMN_NAME_RECORD_ID + ", "
                        + Version.COLUMN_NAME_FILE_PATH + ", "
                        + Version.COLUMN_NAME_CREATED_ON
                        + " FROM " + Core.Db.Version.DOCUMENT_NAME
                        + " WHERE " + Version.COLUMN_NAME_RECORD_ID + " = @recordId"
                        + " ORDER BY " + Version.COLUMN_NAME_CREATED_ON + " DESC"
                        + " LIMIT 1"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(recordId));

                        using (var reader = command.ExecuteReader())
                        {
                            if (reader.Read())
                            {
                                var version = new Version
                                {
                                    Id = (long)reader[Version.COLUMN_NAME_ID],
                                    RecordId = ((long)reader[Version.COLUMN_NAME_RECORD_ID]).ToString(),
                                    FilePath = (string)reader[Version.COLUMN_NAME_FILE_PATH],
                                    CreatedOn = DateTime.Parse((string)reader[Version.COLUMN_NAME_CREATED_ON])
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.Notification.DOCUMENT_NAME + "("
                        + Notification.COLUMN_NAME_ASSIGNED_BY + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_ON + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Notification.COLUMN_NAME_MESSAGE + ", "
                        + Notification.COLUMN_NAME_IS_READ + ")"
                        + " VALUES(@assignedBy, @assignedOn, @assignedTo, @message, @isRead);"
                        + " SELECT last_insert_rowid();"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@assignedBy", !string.IsNullOrEmpty(notification.AssignedBy) ? (object)int.Parse(notification.AssignedBy) : DBNull.Value);
                        _ = command.Parameters.AddWithValue("@assignedOn", notification.AssignedOn.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@assignedTo", !string.IsNullOrEmpty(notification.AssignedTo) ? (object)int.Parse(notification.AssignedTo) : DBNull.Value);
                        _ = command.Parameters.AddWithValue("@message", notification.Message ?? string.Empty);
                        _ = command.Parameters.AddWithValue("@isRead", notification.IsRead ? 1 : 0);

                        var id = (long)command.ExecuteScalar();
                        return id.ToString();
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand(conn))
                    {
                        var inClause = AddIdParameters(command, parsedIds);
                        command.CommandText = "UPDATE " + Core.Db.Notification.DOCUMENT_NAME
                            + " SET " + Notification.COLUMN_NAME_IS_READ + " = 1"
                            + " WHERE " + Notification.COLUMN_NAME_ID + " IN " + inClause + ";";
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand(conn))
                    {
                        var inClause = AddIdParameters(command, parsedIds);
                        command.CommandText = "UPDATE " + Core.Db.Notification.DOCUMENT_NAME
                            + " SET " + Notification.COLUMN_NAME_IS_READ + " = 0"
                            + " WHERE " + Notification.COLUMN_NAME_ID + " IN " + inClause + ";";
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

                    using (var conn = new SQLiteConnection(_connectionString))
                    {
                        conn.Open();

                        using (var command = new SQLiteCommand(conn))
                        {
                            var inClause = AddIdParameters(command, parsedIds);
                            command.CommandText = "DELETE FROM " + Core.Db.Notification.DOCUMENT_NAME
                                + " WHERE " + Notification.COLUMN_NAME_ID + " IN " + inClause + ";";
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + Notification.COLUMN_NAME_ID + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_BY + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_ON + ", "
                        + Notification.COLUMN_NAME_ASSIGNED_TO + ", "
                        + Notification.COLUMN_NAME_MESSAGE + ", "
                        + Notification.COLUMN_NAME_IS_READ
                        + " FROM " + Core.Db.Notification.DOCUMENT_NAME
                        + " WHERE " + "(LOWER(" + Notification.COLUMN_NAME_MESSAGE + ")" + " LIKE @keyword"
                        + " AND " + Notification.COLUMN_NAME_ASSIGNED_TO + " = @assignedTo)"
                        + " ORDER BY " + Notification.COLUMN_NAME_ASSIGNED_ON + " DESC"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@keyword", "%" + (keyword ?? string.Empty).ToLower() + "%");
                        _ = command.Parameters.AddWithValue("@assignedTo", int.Parse(assignedTo));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var notification = new Notification
                                {
                                    Id = (long)reader[Notification.COLUMN_NAME_ID],
                                    AssignedBy = ((long)reader[Notification.COLUMN_NAME_ASSIGNED_BY]).ToString(),
                                    AssignedOn = DateTime.Parse((string)reader[Notification.COLUMN_NAME_ASSIGNED_ON]),
                                    AssignedTo = ((long)reader[Notification.COLUMN_NAME_ASSIGNED_TO]).ToString(),
                                    Message = (string)reader[Notification.COLUMN_NAME_MESSAGE],
                                    IsRead = (long)reader[Notification.COLUMN_NAME_IS_READ] == 1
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT COUNT(*)"
                        + " FROM " + Core.Db.Notification.DOCUMENT_NAME
                        + " WHERE (" + Notification.COLUMN_NAME_ASSIGNED_TO + " = @assignedTo"
                        + " AND " + Notification.COLUMN_NAME_IS_READ + " = 0)"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@assignedTo", int.Parse(assignedTo));
                        var count = (long)command.ExecuteScalar();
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
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("INSERT INTO " + Core.Db.Approver.DOCUMENT_NAME + "("
                        + Approver.COLUMN_NAME_USER_ID + ", "
                        + Approver.COLUMN_NAME_RECORD_ID + ", "
                        + Approver.COLUMN_NAME_APPROVED + ", "
                        + Approver.COLUMN_NAME_APPROVED_ON + ") VALUES(@userId, @recordId, @approved, @approvedOn);"
                        + " SELECT last_insert_rowid();"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(approver.UserId));
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(approver.RecordId));
                        _ = command.Parameters.AddWithValue("@approved", approver.Approved ? 1 : 0);
                        _ = command.Parameters.AddWithValue("@approvedOn", approver.ApprovedOn == null ? (object)DBNull.Value : approver.ApprovedOn.Value.ToString(DATE_TIME_FORMAT));

                        var id = (long)command.ExecuteScalar();
                        return id.ToString();
                    }
                }
            }
        }

        public override void UpdateApprover(string approverId, Core.Db.Approver approver)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("UPDATE " + Core.Db.Approver.DOCUMENT_NAME + " SET "
                        + Approver.COLUMN_NAME_USER_ID + " = @userId, "
                        + Approver.COLUMN_NAME_RECORD_ID + " = @recordId, "
                        + Approver.COLUMN_NAME_APPROVED + " = @approved, "
                        + Approver.COLUMN_NAME_APPROVED_ON + " = @approvedOn"
                        + " WHERE "
                        + Approver.COLUMN_NAME_ID + " = @approverId;"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(approver.UserId));
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(approver.RecordId));
                        _ = command.Parameters.AddWithValue("@approved", approver.Approved ? 1 : 0);
                        _ = command.Parameters.AddWithValue("@approvedOn", approver.ApprovedOn == null ? (object)DBNull.Value : approver.ApprovedOn.Value.ToString(DATE_TIME_FORMAT));
                        _ = command.Parameters.AddWithValue("@approverId", int.Parse(approverId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteApproversByRecordId(string recordId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_RECORD_ID + " = @recordId;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(recordId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteApprovedApprovers(string recordId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_RECORD_ID + " = @recordId"
                        + " AND " + Approver.COLUMN_NAME_APPROVED + " = 1"
                        + ";"
                        , conn))
                    {
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(recordId));
                        _ = command.ExecuteNonQuery();
                    }
                }
            }
        }

        public override void DeleteApproversByUserId(string userId)
        {
            lock (_padlock)
            {
                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("DELETE FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_USER_ID + " = @userId;", conn))
                    {
                        _ = command.Parameters.AddWithValue("@userId", int.Parse(userId));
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

                using (var conn = new SQLiteConnection(_connectionString))
                {
                    conn.Open();

                    using (var command = new SQLiteCommand("SELECT "
                        + Approver.COLUMN_NAME_ID + ", "
                        + Approver.COLUMN_NAME_USER_ID + ", "
                        + Approver.COLUMN_NAME_RECORD_ID + ", "
                        + Approver.COLUMN_NAME_APPROVED + ", "
                        + Approver.COLUMN_NAME_APPROVED_ON
                        + " FROM " + Core.Db.Approver.DOCUMENT_NAME
                        + " WHERE " + Approver.COLUMN_NAME_RECORD_ID + " = @recordId"
                        + ";", conn))
                    {
                        _ = command.Parameters.AddWithValue("@recordId", int.Parse(recordId));

                        using (var reader = command.ExecuteReader())
                        {
                            while (reader.Read())
                            {
                                var approver = new Approver
                                {
                                    Id = (long)reader[Approver.COLUMN_NAME_ID],
                                    UserId = ((long)reader[Approver.COLUMN_NAME_USER_ID]).ToString(),
                                    RecordId = ((long)reader[Approver.COLUMN_NAME_RECORD_ID]).ToString(),
                                    Approved = (long)reader[Approver.COLUMN_NAME_APPROVED] == 1,
                                    ApprovedOn = reader[Approver.COLUMN_NAME_APPROVED_ON] == DBNull.Value ? null : (DateTime?)DateTime.Parse((string)reader[Approver.COLUMN_NAME_APPROVED_ON])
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
