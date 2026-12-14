using System; using System.Collections.Generic; using System.Diagnostics; using System.Drawing; using System.IO; using System.Threading; using System.Windows.Forms;
using CourseStudentRegistration.Data; using CourseStudentRegistration.Models; using CourseStudentRegistration.Services; using CourseStudentRegistration.UI;

class PerfNav2
{
    static int Pump(int ms, out long maxGap)
    {
        // pumps messages for ms and reports the longest time the UI thread was away from the loop (= visible freeze)
        Stopwatch sw = Stopwatch.StartNew(); long last = 0; maxGap = 0; int n = 0;
        while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); long now = sw.ElapsedMilliseconds; if (now - last > maxGap) maxGap = now - last; last = now; Thread.Sleep(1); n++; }
        return n;
    }
    static void Main(string[] a)
    {
        int N = a.Length > 0 ? int.Parse(a[0]) : 200;
        Environment.SetEnvironmentVariable("COURSEMGR_DATA", Path.Combine(Path.GetTempPath(), "cm_p_" + Guid.NewGuid().ToString("N")));
        Application.EnableVisualStyles(); FontManager.Load(); Database.Initialize(); AppConfig.Load(); AppConfig.SetLanguage("fa-AF");
        for (int c = 0; c < 12; c++) Database.SaveCourse(new Course { Name = "Course " + c, Fee = 1000 + c * 100, Currency = "AFN", IsActive = true });
        var courses = Database.GetCourses(false); bool ex; var rnd = new Random(1);
        for (int i = 0; i < N; i++) { var co = courses[i % courses.Count]; int id = Database.Enroll(new Student { FullName = "Student " + i, FatherName = "Father " + i, Phone = "07" + (10000000 + i) }, co.Id, DateTime.Today.AddDays(-rnd.Next(300)), co.Fee, 0, "AFN", co.Fee / 2, "", out ex); Database.AddPayment(id, DateTime.Today.AddDays(-rnd.Next(100)), 100, "AFN", 66.8m, ""); }
        MainForm f = new MainForm(); f.Location = new Point(0, 0); f.Size = new Size(1320, 800); f.Show();
        long g; Pump(1200, out g);
        string[] names = { "dashboard", "enroll", "students", "courses", "payments", "reports", "settings" };
        Console.WriteLine("N=" + N + " students");
        Console.WriteLine("page        call-ms  max-ui-gap-ms(first 600ms after click)");
        long worstCall = 0, worstGap = 0;
        for (int round = 0; round < 2; round++)
            for (int i = 0; i < 7; i++)
            {
                Stopwatch sw = Stopwatch.StartNew(); f.Navigate(i); long call = sw.ElapsedMilliseconds; Stopwatch w2 = Stopwatch.StartNew(); long gg0; while (f.CurrentPage != i && w2.ElapsedMilliseconds < 5000) { Application.DoEvents(); Thread.Sleep(1); } call = sw.ElapsedMilliseconds;
                Pump(600, out g);
                Console.WriteLine((round == 0 ? "1st " : "2nd ") + names[i].PadRight(10) + call.ToString().PadLeft(6) + g.ToString().PadLeft(10));
                if (call > worstCall) worstCall = call; if (g > worstGap) worstGap = g;
            }
        // rapid-fire clicking (12 clicks 25ms apart), then settle
        Stopwatch r = Stopwatch.StartNew(); long maxRapidCall = 0;
        int[] seq = { 2, 4, 0, 3, 5, 1, 6, 2, 4, 3, 0, 5 };
        foreach (int i in seq) { Stopwatch s2 = Stopwatch.StartNew(); if (Environment.GetEnvironmentVariable("NOANIM")=="1") f.Navigate(i,false); else f.Navigate(i); if (s2.ElapsedMilliseconds > maxRapidCall) maxRapidCall = s2.ElapsedMilliseconds; Pump(25, out g); }
        Pump(1200, out g);
        Console.WriteLine("rapid x12: total " + r.ElapsedMilliseconds + " ms, slowest single Navigate call " + maxRapidCall + " ms");
        Console.WriteLine("WORST single Navigate call: " + worstCall + " ms ; worst UI gap: " + worstGap + " ms");
        Environment.Exit(0);
    }
}
