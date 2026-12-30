#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

using Microsoft.Data.Sqlite;
using Newtonsoft.Json;
using ShareX.HelpersLib;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX.HistoryLib
{
    public class HistoryManagerSQLite : HistoryManager, IDisposable
    {
        /// <summary>
        /// Raised after items are appended, edited or deleted, on the thread that changed the history.
        /// The event is static, so subscribers keep working when the history database reconnects.
        /// </summary>
        public static event EventHandler<HistoryChangedEventArgs> HistoryChanged;

        private SqliteConnection connection;
        // One connection serves the history window, uploads finishing in the background and shutdown; SQLite connections are not
        // thread safe, and closing one during another thread's transaction failed with "cannot rollback - no transaction is active".
        private readonly object connectionLock = new object();
        private bool disposed;

        public HistoryManagerSQLite(string filePath) : base(filePath)
        {
        }

        /// <summary>Opens the database on first use, so startup does not wait for it. The caller holds <see cref="connectionLock"/>.</summary>
        private SqliteConnection EnsureConnection()
        {
            if (connection == null)
            {
                FileHelpers.CreateDirectoryFromFilePath(FilePath);

                SqliteConnection newConnection = new SqliteConnection($"Data Source={FilePath}");

                try
                {
                    newConnection.Open();
                    InitializeDatabase(newConnection);
                }
                catch
                {
                    // Do not keep a half-initialized connection; the next use tries again.
                    newConnection.Dispose();
                    throw;
                }

                connection = newConnection;
            }

            return connection;
        }

        private static void InitializeDatabase(SqliteConnection connection)
        {
            using (SqliteCommand cmd = connection.CreateCommand())
            {
                cmd.CommandText = @"
PRAGMA busy_timeout = 5000;
PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA temp_store = MEMORY;
CREATE TABLE IF NOT EXISTS History (
    Id INTEGER PRIMARY KEY AUTOINCREMENT,
    FileName TEXT,
    FilePath TEXT,
    DateTime TEXT,
    Type TEXT,
    Host TEXT,
    URL TEXT,
    ThumbnailURL TEXT,
    DeletionURL TEXT,
    ShortenedURL TEXT,
    Tags TEXT
);
";
                cmd.ExecuteNonQuery();
            }
        }

        internal override List<HistoryItem> Load(string dbPath)
        {
            lock (connectionLock)
            {
                return disposed ? new List<HistoryItem>() : LoadCore();
            }
        }

        private List<HistoryItem> LoadCore()
        {
            using (SqliteCommand cmd = new SqliteCommand("SELECT * FROM History;", EnsureConnection()))
            {
                return ReadItems(cmd);
            }
        }

        /// <summary>
        /// Returns up to <paramref name="count"/> items that have a file path, newest first (highest Id first).
        /// To get the next page, pass the Id of the last returned item as <paramref name="beforeId"/>. Pass 0 for the first page.
        /// <paramref name="search"/> matches the file name, the file path or the tags, which hold the text recognized in a capture.
        /// SQLite LIKE ignores case for ASCII letters only. Returns no items after the database closed.
        /// </summary>
        public List<HistoryItem> GetFileHistoryPage(long beforeId, int count, string search)
        {
            lock (connectionLock)
            {
                return disposed ? new List<HistoryItem>() : GetFileHistoryPageCore(beforeId, count, search);
            }
        }

        private List<HistoryItem> GetFileHistoryPageCore(long beforeId, int count, string search)
        {
            using (SqliteCommand cmd = EnsureConnection().CreateCommand())
            {
                bool hasSearch = !string.IsNullOrEmpty(search);
                string idClause = beforeId > 0 ? "AND Id < @BeforeId" : "";
                string searchClause = hasSearch
                    ? "AND (FileName LIKE @Pattern ESCAPE '!' OR FilePath LIKE @Pattern ESCAPE '!' OR Tags LIKE @Pattern ESCAPE '!')"
                    : "";
                cmd.CommandText = $@"
SELECT * FROM History
WHERE FilePath IS NOT NULL AND FilePath <> ''
{idClause}
{searchClause}
ORDER BY Id DESC
LIMIT @Count;";
                if (beforeId > 0)
                {
                    cmd.Parameters.AddWithValue("@BeforeId", beforeId);
                }
                if (hasSearch)
                {
                    cmd.Parameters.AddWithValue("@Pattern", "%" + EscapeLikePattern(search) + "%");
                }
                cmd.Parameters.AddWithValue("@Count", count);
                return ReadItems(cmd);
            }
        }

        private static string EscapeLikePattern(string text)
        {
            return text.Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");
        }

        private static List<HistoryItem> ReadItems(SqliteCommand cmd)
        {
            List<HistoryItem> items = new List<HistoryItem>();

            using (SqliteDataReader reader = cmd.ExecuteReader())
            {
                int id = reader.GetOrdinal("Id");
                int fileName = reader.GetOrdinal("FileName");
                int filePath = reader.GetOrdinal("FilePath");
                int dateTime = reader.GetOrdinal("DateTime");
                int type = reader.GetOrdinal("Type");
                int host = reader.GetOrdinal("Host");
                int url = reader.GetOrdinal("URL");
                int thumbnailURL = reader.GetOrdinal("ThumbnailURL");
                int deletionURL = reader.GetOrdinal("DeletionURL");
                int shortenedURL = reader.GetOrdinal("ShortenedURL");
                int tags = reader.GetOrdinal("Tags");

                string GetText(int ordinal) => reader.IsDBNull(ordinal) ? "" : reader.GetString(ordinal);

                while (reader.Read())
                {
                    HistoryItem item = new HistoryItem()
                    {
                        Id = reader.GetInt64(id),
                        FileName = GetText(fileName),
                        FilePath = GetText(filePath),
                        DateTime = DateTime.Parse(GetText(dateTime)),
                        Type = GetText(type),
                        Host = GetText(host),
                        URL = GetText(url),
                        ThumbnailURL = GetText(thumbnailURL),
                        DeletionURL = GetText(deletionURL),
                        ShortenedURL = GetText(shortenedURL),
                        Tags = JsonConvert.DeserializeObject<Dictionary<string, string>>(GetText(tags))
                    };

                    items.Add(item);
                }
            }

            return items;
        }

        protected override bool Append(string dbPath, IEnumerable<HistoryItem> historyItems)
        {
            HistoryItem[] items = historyItems.ToArray();

            lock (connectionLock)
            {
                // A write that arrives after shutdown is reported as not saved instead of failing on a closed connection.
                if (disposed)
                {
                    return false;
                }

                AppendCore(items);
            }

            OnHistoryChanged(HistoryChangeKind.Added, items);
            return true;
        }

        private void AppendCore(IEnumerable<HistoryItem> historyItems)
        {
            SqliteConnection connection = EnsureConnection();

            using (SqliteTransaction transaction = connection.BeginTransaction())
            {
                foreach (HistoryItem item in historyItems)
                {
                    using (SqliteCommand cmd = connection.CreateCommand())
                    {
                        cmd.CommandText = @"
INSERT INTO History
(FileName, FilePath, DateTime, Type, Host, URL, ThumbnailURL, DeletionURL, ShortenedURL, Tags)
VALUES (@FileName, @FilePath, @DateTime, @Type, @Host, @URL, @ThumbnailURL, @DeletionURL, @ShortenedURL, @Tags);
SELECT last_insert_rowid();";
                        cmd.Parameters.AddWithValue("@FileName", item.FileName ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@FilePath", item.FilePath ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@DateTime", item.DateTime.ToString("o") ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@Type", item.Type ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@Host", item.Host ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@URL", item.URL ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@ThumbnailURL", item.ThumbnailURL ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@DeletionURL", item.DeletionURL ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@ShortenedURL", item.ShortenedURL ?? (object)DBNull.Value);
                        cmd.Parameters.AddWithValue("@Tags", item.Tags != null ? JsonConvert.SerializeObject(item.Tags) : (object)DBNull.Value);
                        item.Id = (long)cmd.ExecuteScalar();
                    }
                }

                transaction.Commit();
            }
        }

        private void OnHistoryChanged(HistoryChangeKind kind, IReadOnlyList<HistoryItem> items)
        {
            if (items.Count > 0)
            {
                HistoryChanged?.Invoke(this, new HistoryChangedEventArgs(kind, items));
            }
        }

        public void Edit(HistoryItem item)
        {
            lock (connectionLock)
            {
                if (disposed)
                {
                    return;
                }

                EditCore(item);
            }

            OnHistoryChanged(HistoryChangeKind.Edited, new[] { item });
        }

        private void EditCore(HistoryItem item)
        {
            SqliteConnection connection = EnsureConnection();

            using (SqliteTransaction transaction = connection.BeginTransaction())
            using (SqliteCommand cmd = connection.CreateCommand())
            {
                cmd.CommandText = @"
UPDATE History SET
FileName = @FileName,
FilePath = @FilePath,
DateTime = @DateTime,
Type = @Type,
Host = @Host,
URL = @URL,
ThumbnailURL = @ThumbnailURL,
DeletionURL = @DeletionURL,
ShortenedURL = @ShortenedURL,
Tags = @Tags
WHERE Id = @Id;";
                cmd.Parameters.AddWithValue("@FileName", item.FileName ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@FilePath", item.FilePath ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@DateTime", item.DateTime.ToString("o") ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@Type", item.Type ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@Host", item.Host ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@URL", item.URL ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@ThumbnailURL", item.ThumbnailURL ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@DeletionURL", item.DeletionURL ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@ShortenedURL", item.ShortenedURL ?? (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@Tags", item.Tags != null ? JsonConvert.SerializeObject(item.Tags) : (object)DBNull.Value);
                cmd.Parameters.AddWithValue("@Id", item.Id);
                cmd.ExecuteNonQuery();

                transaction.Commit();
            }
        }

        public void Delete(params HistoryItem[] items)
        {
            if (items == null || items.Length == 0)
            {
                return;
            }

            lock (connectionLock)
            {
                if (disposed)
                {
                    return;
                }

                DeleteCore(items);
            }

            OnHistoryChanged(HistoryChangeKind.Deleted, items);
        }

        private void DeleteCore(HistoryItem[] items)
        {
            SqliteConnection connection = EnsureConnection();

            using (SqliteTransaction transaction = connection.BeginTransaction())
            using (SqliteCommand cmd = connection.CreateCommand())
            {
                cmd.CommandText = "DELETE FROM History WHERE Id = @Id;";
                SqliteParameter idParam = cmd.CreateParameter();
                idParam.ParameterName = "@Id";
                cmd.Parameters.Add(idParam);

                foreach (HistoryItem item in items)
                {
                    idParam.Value = item.Id;
                    cmd.ExecuteNonQuery();
                }

                transaction.Commit();
            }
        }

        public void MigrateFromJSON(string jsonFilePath)
        {
            HistoryManagerJSON jsonManager = new HistoryManagerJSON(jsonFilePath);
            List<HistoryItem> items = jsonManager.Load(jsonFilePath);

            if (items.Count > 0)
            {
                Append(items);
            }
        }

        /// <summary>How long closing waits for queued writes before it leaves the database to close after the last one.</summary>
        internal TimeSpan CloseTimeout { get; set; } = TimeSpan.FromSeconds(10);

        internal bool IsClosed
        {
            get
            {
                lock (connectionLock)
                {
                    return disposed;
                }
            }
        }

        /// <summary>
        /// Refuses new background writes, then waits for the accepted ones. If they are still running after <see cref="CloseTimeout"/>,
        /// the database is not closed under them: it closes when the last one finishes, the delay is logged, and process exit
        /// waits for it (see <see cref="HistoryManager.FinishBeforeProcessExit"/>).
        /// </summary>
        public void Dispose()
        {
            Task pending = CloseBackgroundWrites();

            if (!WaitForWrites(pending, CloseTimeout))
            {
                DebugHelper.WriteLine($"History writes are still running after {CloseTimeout.TotalSeconds:0} seconds; the history database closes when they finish.");
                Task closing = pending.ContinueWith(_ => CloseConnection(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                // The application may be exiting now; the process waits for these writes instead of abandoning them.
                FinishBeforeProcessExit(closing);
                return;
            }

            CloseConnection();
        }

        private void CloseConnection()
        {
            lock (connectionLock)
            {
                if (disposed)
                {
                    return;
                }

                disposed = true;

                if (connection != null)
                {
                    connection.Close();
                    connection.Dispose();
                    SqliteConnection.ClearPool(connection);
                }
            }
        }
    }
}
