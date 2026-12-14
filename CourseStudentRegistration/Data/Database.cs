using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using CourseStudentRegistration.Models;
using CourseStudentRegistration.Services;

namespace CourseStudentRegistration.Data
{
    /// <summary>An expected, user-facing error. Key is a localization key.</summary>
    public class AppException : Exception
    {
        public string Key { get; private set; }
        public string Detail { get; private set; }
        public AppException(string key) : base(key) { Key = key; Detail = ""; }
        public AppException(string key, string detail) : base(key) { Key = key; Detail = detail ?? ""; }
    }

    /// <summary>Local SQLite storage. Creates the database file and all tables on first run.</summary>
    public static class Database
    {
        public const int SchemaVersion = 1;

        public static string DataFolder
        {
            get
            {
                string env = Environment.GetEnvironmentVariable("COURSEMGR_DATA");
                if (!string.IsNullOrEmpty(env)) return env;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CourseManager");
            }
        }

        public static string DataFile { get { return Path.Combine(DataFolder, "courses.db"); } }

        public static SQLiteConnection Open()
        {
            Directory.CreateDirectory(DataFolder);
            SQLiteConnection c = new SQLiteConnection("Data Source=" + DataFile + ";Version=3;");
            c.Open();
            Exec(c, null, "PRAGMA foreign_keys = ON");
            return c;
        }

        // ---------- low level helpers ----------
        public static SQLiteCommand Cmd(SQLiteConnection c, SQLiteTransaction t, string sql, params object[] kv)
        {
            SQLiteCommand cmd = new SQLiteCommand(sql, c);
            if (t != null) cmd.Transaction = t;
            for (int i = 0; i + 1 < kv.Length; i += 2)
                cmd.Parameters.AddWithValue((string)kv[i], kv[i + 1] ?? DBNull.Value);
            return cmd;
        }

        public static void Exec(SQLiteConnection c, SQLiteTransaction t, string sql, params object[] kv)
        {
            using (SQLiteCommand cmd = Cmd(c, t, sql, kv)) cmd.ExecuteNonQuery();
            // A statement outside a transaction is committed at once. Inside a transaction the caller calls Touch() after Commit().
            if (t == null && ChangesData(sql)) Touch();
        }

        private static bool ChangesData(string sql)
        {
            string s = (sql ?? "").TrimStart();
            return !(s.StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase) || s.StartsWith("VACUUM", StringComparison.OrdinalIgnoreCase) || s.StartsWith("SELECT", StringComparison.OrdinalIgnoreCase));
        }

        // ---------- change counter and read cache ----------
        // Every committed write raises DataVersion. Pages remember the version they were filled with, so switching back to an
        // unchanged page needs no database access at all, and the lists below are read from the file only once per version.
        private static long _version;
        public static long DataVersion { get { return Interlocked.Read(ref _version); } }
        public static void Touch() { Interlocked.Increment(ref _version); }

        private sealed class Slot<T> where T : class { public long Version; public T Value; }
        private static readonly object CacheLock = new object();
        private static Slot<List<Student>> _cStudents;
        private static Slot<List<Course>> _cCoursesAll, _cCoursesActive;
        private static Slot<List<EnrollmentView>> _cEnroll;
        private static Slot<List<PaymentView>> _cPay;
        private static Slot<Dictionary<string, string>> _cSettings;

        private static T Cached<T>(ref Slot<T> slot, Func<T> load) where T : class
        {
            long v = DataVersion;                                   // read before loading: a write during the load makes the entry stale
            lock (CacheLock) { if (slot != null && slot.Version == v) return slot.Value; }
            T value = load();
            lock (CacheLock) { slot = new Slot<T> { Version = v, Value = value }; }
            return value;
        }

        /// <summary>True when every cached list is current, so opening any page needs no database reads.</summary>
        public static bool IsWarm
        {
            get
            {
                long v = DataVersion;
                lock (CacheLock)
                    return Fresh(_cStudents, v) && Fresh(_cCoursesAll, v) && Fresh(_cCoursesActive, v) && Fresh(_cEnroll, v) && Fresh(_cPay, v) && Fresh(_cSettings, v);
            }
        }
        private static bool Fresh<T>(Slot<T> s, long v) where T : class { return s != null && s.Version == v; }

        /// <summary>Reads everything the pages need into the cache. Safe to call from a background thread.</summary>
        public static void Warm()
        {
            GetStudents(); GetCourses(false); GetCourses(true); LoadEnrollments(); LoadPayments(); GetRate();
        }

        public static object Scalar(SQLiteConnection c, SQLiteTransaction t, string sql, params object[] kv)
        {
            using (SQLiteCommand cmd = Cmd(c, t, sql, kv)) return cmd.ExecuteScalar();
        }

        static string Str(IDataRecord r, string col) { object o = r[col]; return o == DBNull.Value ? "" : Convert.ToString(o, CultureInfo.InvariantCulture); }
        static int Int(IDataRecord r, string col) { object o = r[col]; return o == DBNull.Value ? 0 : Convert.ToInt32(o, CultureInfo.InvariantCulture); }
        static DateTime Day(IDataRecord r, string col)
        {
            DateTime d;
            return DateTime.TryParseExact(Str(r, col), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.Today;
        }
        public static string Now() { return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture); }
        public static string D(DateTime d) { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }

        // ---------- schema ----------
        public static void Initialize()
        {
            using (SQLiteConnection c = Open())
            using (SQLiteTransaction t = c.BeginTransaction())
            {
                Exec(c, t, @"CREATE TABLE IF NOT EXISTS Users(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Username TEXT NOT NULL UNIQUE,
                    FullName TEXT NOT NULL,
                    Role TEXT NOT NULL DEFAULT 'admin',
                    CreatedAt TEXT NOT NULL)");
                Exec(c, t, @"CREATE TABLE IF NOT EXISTS Students(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    FullName TEXT NOT NULL COLLATE NOCASE,
                    FatherName TEXT NOT NULL DEFAULT '' COLLATE NOCASE,
                    Phone TEXT NOT NULL DEFAULT '',
                    Address TEXT NOT NULL DEFAULT '',
                    Notes TEXT NOT NULL DEFAULT '',
                    CreatedAt TEXT NOT NULL,
                    IsLegacy INTEGER NOT NULL DEFAULT 0,
                    UNIQUE(FullName, FatherName, Phone))");
                Exec(c, t, @"CREATE TABLE IF NOT EXISTS Courses(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    Fee TEXT NOT NULL DEFAULT '0',
                    Currency TEXT NOT NULL DEFAULT 'AFN' CHECK(Currency IN ('AFN','USD')),
                    DurationMonths INTEGER NOT NULL DEFAULT 0,
                    Description TEXT NOT NULL DEFAULT '',
                    IsActive INTEGER NOT NULL DEFAULT 1,
                    CreatedAt TEXT NOT NULL)");
                Exec(c, t, @"CREATE TABLE IF NOT EXISTS Enrollments(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    StudentId INTEGER NOT NULL REFERENCES Students(Id) ON DELETE RESTRICT,
                    CourseId INTEGER NOT NULL REFERENCES Courses(Id) ON DELETE RESTRICT,
                    EnrollDate TEXT NOT NULL,
                    Fee TEXT NOT NULL,
                    Discount TEXT NOT NULL DEFAULT '0',
                    Currency TEXT NOT NULL CHECK(Currency IN ('AFN','USD','')),
                    ExchangeRate TEXT NOT NULL,
                    Notes TEXT NOT NULL DEFAULT '',
                    IsLegacy INTEGER NOT NULL DEFAULT 0,
                    LegacyId INTEGER UNIQUE,
                    CreatedAt TEXT NOT NULL,
                    UNIQUE(StudentId, CourseId))");
                Exec(c, t, @"CREATE TABLE IF NOT EXISTS Payments(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    EnrollmentId INTEGER NOT NULL REFERENCES Enrollments(Id) ON DELETE RESTRICT,
                    PaymentDate TEXT NOT NULL,
                    Amount TEXT NOT NULL,
                    Currency TEXT NOT NULL CHECK(Currency IN ('AFN','USD','')),
                    ExchangeRate TEXT NOT NULL,
                    Notes TEXT NOT NULL DEFAULT '',
                    IsLegacy INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL)");
                Exec(c, t, @"CREATE TABLE IF NOT EXISTS ExchangeRates(
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    RateDate TEXT NOT NULL,
                    UsdToAfn TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL)");
                Exec(c, t, "CREATE TABLE IF NOT EXISTS AppSettings(Key TEXT PRIMARY KEY, Value TEXT NOT NULL)");
                Exec(c, t, "CREATE INDEX IF NOT EXISTS IX_Enroll_Student ON Enrollments(StudentId)");
                Exec(c, t, "CREATE INDEX IF NOT EXISTS IX_Enroll_Course ON Enrollments(CourseId)");
                Exec(c, t, "CREATE INDEX IF NOT EXISTS IX_Pay_Enroll ON Payments(EnrollmentId)");
                Exec(c, t, "CREATE INDEX IF NOT EXISTS IX_Pay_Date ON Payments(PaymentDate)");

                // first run defaults
                Exec(c, t, "INSERT OR IGNORE INTO Users(Username, FullName, Role, CreatedAt) VALUES('admin','Administrator','admin',@n)", "@n", Now());
                Exec(c, t, "INSERT OR IGNORE INTO AppSettings(Key, Value) VALUES('UsdRate', @v)", "@v", Money.ToDb(Money.DefaultRate));
                Exec(c, t, "INSERT OR IGNORE INTO AppSettings(Key, Value) VALUES('Language', 'fa-AF')");
                Exec(c, t, "INSERT OR IGNORE INTO AppSettings(Key, Value) VALUES('DisplayCurrency', 'AFN')");
                Exec(c, t, "INSERT OR IGNORE INTO AppSettings(Key, Value) VALUES('FontScale', 'normal')");
                Exec(c, t, "INSERT OR IGNORE INTO AppSettings(Key, Value) VALUES('SchemaVersion', @v)", "@v", SchemaVersion.ToString());
                long rates = Convert.ToInt64(Scalar(c, t, "SELECT COUNT(*) FROM ExchangeRates"));
                if (rates == 0)
                    Exec(c, t, "INSERT INTO ExchangeRates(RateDate, UsdToAfn, CreatedAt) VALUES(@d,@r,@n)", "@d", D(DateTime.Today), "@r", Money.ToDb(Money.DefaultRate), "@n", Now());
                t.Commit();
            }
            Touch();
        }

        // ---------- settings & rates ----------
        public static string GetSetting(string key, string fallback)
        {
            Dictionary<string, string> all = Cached(ref _cSettings, delegate
            {
                Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.Ordinal);
                using (SQLiteConnection c = Open())
                using (SQLiteCommand cmd = Cmd(c, null, "SELECT Key, Value FROM AppSettings"))
                using (IDataReader r = cmd.ExecuteReader())
                    while (r.Read()) d[Convert.ToString(r.GetValue(0))] = Convert.ToString(r.GetValue(1));
                return d;
            });
            string v;
            return all.TryGetValue(key, out v) ? v : fallback;
        }

        public static void SetSetting(string key, string value)
        {
            using (SQLiteConnection c = Open())
                Exec(c, null, "INSERT OR REPLACE INTO AppSettings(Key, Value) VALUES(@k,@v)", "@k", key, "@v", value);
        }

        public static decimal GetRate()
        {
            decimal r = Money.FromDb(GetSetting("UsdRate", Money.ToDb(Money.DefaultRate)));
            return r > 0m ? r : Money.DefaultRate;
        }

        public static void SetRate(decimal rate)
        {
            if (rate <= 0m) throw new AppException("err_rate_invalid");
            using (SQLiteConnection c = Open())
            using (SQLiteTransaction t = c.BeginTransaction())
            {
                Exec(c, t, "INSERT OR REPLACE INTO AppSettings(Key, Value) VALUES('UsdRate',@v)", "@v", Money.ToDb(rate));
                Exec(c, t, "INSERT INTO ExchangeRates(RateDate, UsdToAfn, CreatedAt) VALUES(@d,@r,@n)", "@d", D(DateTime.Today), "@r", Money.ToDb(rate), "@n", Now());
                t.Commit();
            }
            Touch();
        }

        // ---------- students ----------
        static Student ReadStudent(IDataRecord r)
        {
            return new Student
            {
                Id = Int(r, "Id"), FullName = Str(r, "FullName"), FatherName = Str(r, "FatherName"), Phone = Str(r, "Phone"),
                Address = Str(r, "Address"), Notes = Str(r, "Notes"), IsLegacy = Int(r, "IsLegacy") == 1,
                CreatedAt = DateTime.Today
            };
        }

        public static List<Student> GetStudents()
        {
            List<Student> src = Cached(ref _cStudents, delegate
            {
                List<Student> list = new List<Student>();
                using (SQLiteConnection c = Open())
                using (SQLiteCommand cmd = Cmd(c, null, "SELECT * FROM Students ORDER BY FullName COLLATE NOCASE"))
                using (IDataReader r = cmd.ExecuteReader())
                    while (r.Read()) list.Add(ReadStudent(r));
                return list;
            });
            List<Student> copy = new List<Student>(src.Count);      // callers get their own objects, so editing one can never change the cache
            foreach (Student s in src) copy.Add(s.Clone());
            return copy;
        }

        public static Student GetStudent(int id)
        {
            using (SQLiteConnection c = Open())
            using (SQLiteCommand cmd = Cmd(c, null, "SELECT * FROM Students WHERE Id=@i", "@i", id))
            using (IDataReader r = cmd.ExecuteReader())
                return r.Read() ? ReadStudent(r) : null;
        }

        public static int FindStudentId(SQLiteConnection c, SQLiteTransaction t, string name, string father, string phone, int excludeId)
        {
            object o = Scalar(c, t, "SELECT Id FROM Students WHERE FullName=@n COLLATE NOCASE AND FatherName=@f COLLATE NOCASE AND Phone=@p AND Id<>@x",
                "@n", name, "@f", father, "@p", phone, "@x", excludeId);
            return o == null || o == DBNull.Value ? 0 : Convert.ToInt32(o);
        }

        public static void UpdateStudent(Student s)
        {
            using (SQLiteConnection c = Open())
            {
                if (FindStudentId(c, null, s.FullName, s.FatherName, s.Phone, s.Id) != 0) throw new AppException("err_student_duplicate");
                Exec(c, null, "UPDATE Students SET FullName=@n, FatherName=@f, Phone=@p, Address=@a, Notes=@o WHERE Id=@i",
                    "@n", s.FullName, "@f", s.FatherName, "@p", s.Phone, "@a", s.Address ?? "", "@o", s.Notes ?? "", "@i", s.Id);
            }
        }

        public static void DeleteStudent(int id)
        {
            using (SQLiteConnection c = Open())
            {
                long n = Convert.ToInt64(Scalar(c, null, "SELECT COUNT(*) FROM Enrollments WHERE StudentId=@i", "@i", id));
                if (n > 0) throw new AppException("err_student_has_records");
                Exec(c, null, "DELETE FROM Students WHERE Id=@i", "@i", id);
            }
        }

        // ---------- courses ----------
        static Course ReadCourse(IDataRecord r)
        {
            return new Course
            {
                Id = Int(r, "Id"), Name = Str(r, "Name"), Fee = Money.FromDb(r["Fee"]), Currency = Str(r, "Currency"),
                DurationMonths = Int(r, "DurationMonths"), Description = Str(r, "Description"), IsActive = Int(r, "IsActive") == 1,
                StudentCount = Int(r, "StudentCount")
            };
        }

        const string CourseSelect = "SELECT c.*, (SELECT COUNT(*) FROM Enrollments e WHERE e.CourseId=c.Id) AS StudentCount FROM Courses c";

        public static List<Course> GetCourses(bool activeOnly)
        {
            Func<List<Course>> load = delegate
            {
                List<Course> list = new List<Course>();
                using (SQLiteConnection c = Open())
                using (SQLiteCommand cmd = Cmd(c, null, CourseSelect + (activeOnly ? " WHERE c.IsActive=1" : "") + " ORDER BY c.Name COLLATE NOCASE"))
                using (IDataReader r = cmd.ExecuteReader())
                    while (r.Read()) list.Add(ReadCourse(r));
                return list;
            };
            List<Course> src = activeOnly ? Cached(ref _cCoursesActive, load) : Cached(ref _cCoursesAll, load);
            List<Course> copy = new List<Course>(src.Count);
            foreach (Course c in src) copy.Add(c.Clone());
            return copy;
        }

        public static void SaveCourse(Course co)
        {
            using (SQLiteConnection c = Open())
            {
                object dup = Scalar(c, null, "SELECT Id FROM Courses WHERE Name=@n COLLATE NOCASE AND Id<>@i", "@n", co.Name, "@i", co.Id);
                if (dup != null && dup != DBNull.Value) throw new AppException("err_course_duplicate");
                if (co.Id == 0)
                    Exec(c, null, "INSERT INTO Courses(Name, Fee, Currency, DurationMonths, Description, IsActive, CreatedAt) VALUES(@n,@f,@c,@d,@x,@a,@t)",
                        "@n", co.Name, "@f", Money.ToDb(co.Fee), "@c", co.Currency, "@d", co.DurationMonths, "@x", co.Description ?? "", "@a", co.IsActive ? 1 : 0, "@t", Now());
                else
                    Exec(c, null, "UPDATE Courses SET Name=@n, Fee=@f, Currency=@c, DurationMonths=@d, Description=@x, IsActive=@a WHERE Id=@i",
                        "@n", co.Name, "@f", Money.ToDb(co.Fee), "@c", co.Currency, "@d", co.DurationMonths, "@x", co.Description ?? "", "@a", co.IsActive ? 1 : 0, "@i", co.Id);
            }
        }

        public static void SetCourseActive(int id, bool active)
        {
            using (SQLiteConnection c = Open())
                Exec(c, null, "UPDATE Courses SET IsActive=@a WHERE Id=@i", "@a", active ? 1 : 0, "@i", id);
        }

        public static void DeleteCourse(int id)
        {
            using (SQLiteConnection c = Open())
            {
                long n = Convert.ToInt64(Scalar(c, null, "SELECT COUNT(*) FROM Enrollments WHERE CourseId=@i", "@i", id));
                if (n > 0) throw new AppException("err_course_has_records");
                Exec(c, null, "DELETE FROM Courses WHERE Id=@i", "@i", id);
            }
        }

        // ---------- enrollments ----------
        const string EnrollSelect = @"SELECT e.*, s.FullName AS StudentName, s.FatherName AS FatherName, s.Phone AS Phone, c.Name AS CourseName
            FROM Enrollments e JOIN Students s ON s.Id=e.StudentId JOIN Courses c ON c.Id=e.CourseId";

        /// <summary>All enrollments with their paid amounts. The returned objects are shared and must be treated as read-only.</summary>
        public static List<EnrollmentView> LoadEnrollments()
        {
            return new List<EnrollmentView>(Cached(ref _cEnroll, ReadEnrollments));
        }

        private static List<EnrollmentView> ReadEnrollments()
        {
            List<EnrollmentView> list = new List<EnrollmentView>();
            Dictionary<int, EnrollmentView> map = new Dictionary<int, EnrollmentView>();
            using (SQLiteConnection c = Open())
            {
                using (SQLiteCommand cmd = Cmd(c, null, EnrollSelect + " ORDER BY e.EnrollDate DESC, e.Id DESC"))
                using (IDataReader r = cmd.ExecuteReader())
                {
                    int oId = r.GetOrdinal("Id"), oSt = r.GetOrdinal("StudentId"), oCo = r.GetOrdinal("CourseId"), oSn = r.GetOrdinal("StudentName"),
                        oFn = r.GetOrdinal("FatherName"), oPh = r.GetOrdinal("Phone"), oCn = r.GetOrdinal("CourseName"), oDt = r.GetOrdinal("EnrollDate"),
                        oFee = r.GetOrdinal("Fee"), oDis = r.GetOrdinal("Discount"), oCur = r.GetOrdinal("Currency"), oRate = r.GetOrdinal("ExchangeRate"),
                        oNote = r.GetOrdinal("Notes"), oLeg = r.GetOrdinal("IsLegacy");
                    while (r.Read())
                    {
                        EnrollmentView e = new EnrollmentView
                        {
                            Id = Convert.ToInt32(r.GetValue(oId)), StudentId = Convert.ToInt32(r.GetValue(oSt)), CourseId = Convert.ToInt32(r.GetValue(oCo)),
                            StudentName = Txt(r, oSn), FatherName = Txt(r, oFn), Phone = Txt(r, oPh), CourseName = Txt(r, oCn), EnrollDate = DayAt(r, oDt),
                            Fee = Money.FromDb(r.GetValue(oFee)), Discount = Money.FromDb(r.GetValue(oDis)), Currency = Txt(r, oCur), Rate = Money.FromDb(r.GetValue(oRate)),
                            Notes = Txt(r, oNote), IsLegacy = Convert.ToInt32(r.GetValue(oLeg)) == 1
                        };
                        list.Add(e); map[e.Id] = e;
                    }
                }
                using (SQLiteCommand cmd = Cmd(c, null, "SELECT EnrollmentId, Amount, Currency, ExchangeRate FROM Payments"))
                using (IDataReader r = cmd.ExecuteReader())
                    while (r.Read())
                    {
                        EnrollmentView e;
                        if (!map.TryGetValue(Convert.ToInt32(r.GetValue(0)), out e)) continue;
                        e.Paid += Money.Convert(Money.FromDb(r.GetValue(1)), Txt(r, 2), e.Currency, Money.FromDb(r.GetValue(3)));
                    }
            }
            return list;
        }

        static string Txt(IDataRecord r, int i) { object o = r.GetValue(i); return o == DBNull.Value ? "" : Convert.ToString(o, CultureInfo.InvariantCulture); }
        static DateTime DayAt(IDataRecord r, int i)
        {
            DateTime d;
            return DateTime.TryParseExact(Txt(r, i), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.Today;
        }

        /// <summary>Registers a student in a course (creating the student if needed) and records the first payment, all in one transaction.</summary>
        public static int Enroll(Student s, int courseId, DateTime date, decimal fee, decimal discount, string currency, decimal paid, string notes, out bool studentWasExisting)
        {
            studentWasExisting = false;
            decimal rate = GetRate();
            using (SQLiteConnection c = Open())
            using (SQLiteTransaction t = c.BeginTransaction())
            {
                int studentId = FindStudentId(c, t, s.FullName, s.FatherName, s.Phone, 0);
                if (studentId == 0)
                {
                    Exec(c, t, "INSERT INTO Students(FullName, FatherName, Phone, Address, Notes, CreatedAt) VALUES(@n,@f,@p,@a,'',@t)",
                        "@n", s.FullName, "@f", s.FatherName, "@p", s.Phone, "@a", s.Address ?? "", "@t", Now());
                    studentId = Convert.ToInt32(Scalar(c, t, "SELECT last_insert_rowid()"));
                }
                else studentWasExisting = true;

                object dup = Scalar(c, t, "SELECT Id FROM Enrollments WHERE StudentId=@s AND CourseId=@c", "@s", studentId, "@c", courseId);
                if (dup != null && dup != DBNull.Value) throw new AppException("err_already_enrolled");

                Exec(c, t, "INSERT INTO Enrollments(StudentId, CourseId, EnrollDate, Fee, Discount, Currency, ExchangeRate, Notes, CreatedAt) VALUES(@s,@c,@d,@f,@x,@u,@r,@o,@t)",
                    "@s", studentId, "@c", courseId, "@d", D(date), "@f", Money.ToDb(fee), "@x", Money.ToDb(discount), "@u", currency,
                    "@r", Money.ToDb(rate), "@o", notes ?? "", "@t", Now());
                int enrollId = Convert.ToInt32(Scalar(c, t, "SELECT last_insert_rowid()"));

                if (paid > 0m)
                    Exec(c, t, "INSERT INTO Payments(EnrollmentId, PaymentDate, Amount, Currency, ExchangeRate, Notes, CreatedAt) VALUES(@e,@d,@a,@u,@r,@o,@t)",
                        "@e", enrollId, "@d", D(date), "@a", Money.ToDb(paid), "@u", currency, "@r", Money.ToDb(rate), "@o", "", "@t", Now());
                t.Commit();
                Touch();
                return enrollId;
            }
        }

        /// <summary>Lets the user decide the currency of an old enrollment whose currency was never recorded. Nothing is guessed automatically.</summary>
        public static void SetLegacyCurrency(int enrollmentId, string currency)
        {
            if (currency != Cur.AFN && currency != Cur.USD) throw new AppException("err_currency_required");
            decimal rate = GetRate();
            using (SQLiteConnection c = Open())
            using (SQLiteTransaction t = c.BeginTransaction())
            {
                Exec(c, t, "UPDATE Enrollments SET Currency=@u, ExchangeRate=@r WHERE Id=@i AND Currency=''", "@u", currency, "@r", Money.ToDb(rate), "@i", enrollmentId);
                Exec(c, t, "UPDATE Payments SET Currency=@u, ExchangeRate=@r WHERE EnrollmentId=@i AND Currency=''", "@u", currency, "@r", Money.ToDb(rate), "@i", enrollmentId);
                t.Commit();
                Touch();
            }
        }

        // ---------- payments ----------
        /// <summary>All payments. The returned objects are shared and must be treated as read-only.</summary>
        public static List<PaymentView> LoadPayments()
        {
            return new List<PaymentView>(Cached(ref _cPay, ReadPayments));
        }

        private static List<PaymentView> ReadPayments()
        {
            List<PaymentView> list = new List<PaymentView>();
            using (SQLiteConnection c = Open())
            using (SQLiteCommand cmd = Cmd(c, null, @"SELECT p.*, e.StudentId AS StudentId, e.CourseId AS CourseId, s.FullName AS StudentName, co.Name AS CourseName
                FROM Payments p JOIN Enrollments e ON e.Id=p.EnrollmentId JOIN Students s ON s.Id=e.StudentId JOIN Courses co ON co.Id=e.CourseId
                ORDER BY p.PaymentDate DESC, p.Id DESC"))
            using (IDataReader r = cmd.ExecuteReader())
            {
                int oId = r.GetOrdinal("Id"), oEn = r.GetOrdinal("EnrollmentId"), oSt = r.GetOrdinal("StudentId"), oCo = r.GetOrdinal("CourseId"),
                    oSn = r.GetOrdinal("StudentName"), oCn = r.GetOrdinal("CourseName"), oDt = r.GetOrdinal("PaymentDate"), oAm = r.GetOrdinal("Amount"),
                    oCur = r.GetOrdinal("Currency"), oRate = r.GetOrdinal("ExchangeRate"), oNote = r.GetOrdinal("Notes"), oLeg = r.GetOrdinal("IsLegacy");
                while (r.Read())
                    list.Add(new PaymentView
                    {
                        Id = Convert.ToInt32(r.GetValue(oId)), EnrollmentId = Convert.ToInt32(r.GetValue(oEn)), StudentId = Convert.ToInt32(r.GetValue(oSt)), CourseId = Convert.ToInt32(r.GetValue(oCo)),
                        StudentName = Txt(r, oSn), CourseName = Txt(r, oCn), Date = DayAt(r, oDt),
                        Amount = Money.FromDb(r.GetValue(oAm)), Currency = Txt(r, oCur), Rate = Money.FromDb(r.GetValue(oRate)),
                        Notes = Txt(r, oNote), IsLegacy = Convert.ToInt32(r.GetValue(oLeg)) == 1
                    });
            }
            return list;
        }

        public static void AddPayment(int enrollmentId, DateTime date, decimal amount, string currency, decimal rate, string notes)
        {
            if (amount <= 0m) throw new AppException("err_amount_invalid");
            if (rate <= 0m) throw new AppException("err_rate_invalid");
            if (currency != Cur.AFN && currency != Cur.USD) throw new AppException("err_currency_required");
            using (SQLiteConnection c = Open())
            using (SQLiteTransaction t = c.BeginTransaction())
            {
                object cur = Scalar(c, t, "SELECT Currency FROM Enrollments WHERE Id=@i", "@i", enrollmentId);
                if (cur == null || cur == DBNull.Value) throw new AppException("err_enrollment_missing");
                if (Convert.ToString(cur) == "") throw new AppException("err_legacy_currency_first");
                Exec(c, t, "INSERT INTO Payments(EnrollmentId, PaymentDate, Amount, Currency, ExchangeRate, Notes, CreatedAt) VALUES(@e,@d,@a,@u,@r,@o,@t)",
                    "@e", enrollmentId, "@d", D(date), "@a", Money.ToDb(amount), "@u", currency, "@r", Money.ToDb(rate), "@o", notes ?? "", "@t", Now());
                t.Commit();
                Touch();
            }
        }

        public static void DeletePayment(int id)
        {
            using (SQLiteConnection c = Open())
                Exec(c, null, "DELETE FROM Payments WHERE Id=@i", "@i", id);
        }

        // ---------- dashboard ----------
        public static DashboardStats GetDashboard(string displayCurrency)
        {
            DashboardStats st = new DashboardStats { DisplayCurrency = displayCurrency };
            List<EnrollmentView> en = LoadEnrollments();
            List<PaymentView> pay = LoadPayments();
            using (SQLiteConnection c = Open())
            {
                st.TotalStudents = Convert.ToInt32(Scalar(c, null, "SELECT COUNT(*) FROM Students"));
                st.TotalCourses = Convert.ToInt32(Scalar(c, null, "SELECT COUNT(*) FROM Courses"));
            }
            st.TotalEnrollments = en.Count;
            foreach (EnrollmentView e in en)
            {
                if (e.CurrencyUnknown) { st.LegacyUnknownCurrencyCount++; continue; }
                st.TotalFees += Money.Convert(e.NetFee, e.Currency, displayCurrency, e.Rate);
                st.TotalRemaining += Money.Convert(e.Remaining, e.Currency, displayCurrency, e.Rate);
            }
            foreach (PaymentView p in pay)
                if (!p.CurrencyUnknown) st.TotalPaid += Money.Convert(p.Amount, p.Currency, displayCurrency, p.Rate);

            DateTime first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-5);
            for (int i = 0; i < 6; i++)
            {
                DateTime m = first.AddMonths(i);
                decimal sum = 0m;
                foreach (PaymentView p in pay)
                    if (!p.CurrencyUnknown && p.Date.Year == m.Year && p.Date.Month == m.Month)
                        sum += Money.Convert(p.Amount, p.Currency, displayCurrency, p.Rate);
                st.MonthlyPayments.Add(new MonthPoint { Label = m.ToString("yyyy-MM", CultureInfo.InvariantCulture), Value = sum });
            }
            st.RecentEnrollments = en.Take(6).ToList();
            st.RecentPayments = pay.Take(6).ToList();
            return st;
        }
    }
}
