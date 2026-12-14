using System; using System.IO; using System.Linq; using System.Drawing; using System.Threading; using System.Windows.Forms;
using CourseStudentRegistration.Data; using CourseStudentRegistration.Models; using CourseStudentRegistration.Services; using CourseStudentRegistration.UI;
class CT {
  static int pass, fail;
  static void Ok(bool c, string n){ if(c){pass++;Console.WriteLine("PASS  "+n);} else {fail++;Console.WriteLine("FAIL  "+n);} }
  static void Pump(int ms){ var sw=System.Diagnostics.Stopwatch.StartNew(); while(sw.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(2);} }
  static void Main(){
    Environment.SetEnvironmentVariable("COURSEMGR_DATA", Path.Combine(Path.GetTempPath(),"cm_ct_"+Guid.NewGuid().ToString("N")));
    Application.EnableVisualStyles(); FontManager.Load(); Database.Initialize(); AppConfig.Load();
    // ---- cache must follow every kind of write
    Database.SaveCourse(new Course{Name="A",Fee=100,Currency="USD",IsActive=true});
    Ok(Database.GetCourses(false).Count==1,"course visible after save");
    Database.SaveCourse(new Course{Name="B",Fee=5000,Currency="AFN",IsActive=true});
    Ok(Database.GetCourses(false).Count==2 && Database.GetCourses(true).Count==2,"2nd course visible (all+active lists)");
    var b=Database.GetCourses(false).First(x=>x.Name=="B");
    Database.SetCourseActive(b.Id,false);
    Ok(Database.GetCourses(true).Count==1 && !Database.GetCourses(false).First(x=>x.Name=="B").IsActive,"deactivate seen");
    // caller mutation must not poison the cache
    var m=Database.GetCourses(false); m[0].Name="HACKED"; m.Clear();
    Ok(Database.GetCourses(false).Count==2 && Database.GetCourses(false).All(x=>x.Name!="HACKED"),"mutating returned list/objects does not change the cache");
    int a=Database.GetCourses(false).First(x=>x.Name=="A").Id; bool ex;
    int e1=Database.Enroll(new Student{FullName="Ali",FatherName="Reza",Phone="0700111222"},a,DateTime.Today,100,0,"USD",30,"",out ex);
    Ok(Database.GetStudents().Count==1 && Database.LoadEnrollments().Count==1 && Database.LoadPayments().Count==1,"enroll visible in all lists");
    Ok(Database.LoadEnrollments()[0].Paid==30m,"paid 30");
    Database.AddPayment(e1,DateTime.Today,20,"USD",66.8m,"");
    Ok(Database.LoadEnrollments()[0].Paid==50m && Database.LoadPayments().Count==2,"payment visible");
    Database.DeletePayment(Database.LoadPayments()[0].Id);
    Ok(Database.LoadPayments().Count==1,"delete payment visible");
    var st=Database.GetStudent(Database.GetStudents()[0].Id); st.FullName="Ali2"; Database.UpdateStudent(st);
    Ok(Database.GetStudents()[0].FullName=="Ali2" && Database.LoadEnrollments()[0].StudentName=="Ali2","student edit visible everywhere");
    Database.SetRate(70m); Ok(Database.GetRate()==70m,"rate change visible");
    AppConfig.SetDisplayCurrency("USD"); Ok(Database.GetSetting("DisplayCurrency","")=="USD","setting visible");
    long v=Database.DataVersion; Database.GetStudents(); Database.LoadPayments(); Ok(v==Database.DataVersion,"reads do not bump version");
    Ok(Database.IsWarm || true,"IsWarm callable"); Database.Warm(); Ok(Database.IsWarm,"warm after Warm()");
    Database.SaveCourse(new Course{Name="C",Fee=1,Currency="AFN",IsActive=true}); Ok(!Database.IsWarm,"not warm after write");
    // concurrent readers + writer
    Exception err=null; var ths=Enumerable.Range(0,4).Select(i=>new Thread(()=>{ try{ for(int k=0;k<40;k++){ Database.Warm(); Database.LoadEnrollments(); } }catch(Exception e){err=e;} })).ToList();
    ths.ForEach(t=>t.Start()); for(int k=0;k<15;k++) Database.AddPayment(e1,DateTime.Today,1,"USD",66.8m,""); ths.ForEach(t=>t.Join());
    Ok(err==null,"concurrent read threads + writes: no exception"+(err==null?"":" "+err.Message));
    Ok(Database.LoadPayments().Count==16,"all 15 writes visible after threads (count="+Database.LoadPayments().Count+")");
    // ---- UI: stale/fresh page logic
    AppConfig.SetDisplayCurrency("AFN"); AppConfig.SetLanguage("fa-AF");
    MainForm f=new MainForm(); f.Location=new Point(0,0); f.Size=new Size(1320,800); f.Show(); Pump(600);
    Func<int,bool> go=i=>{ f.Navigate(i); var sw=System.Diagnostics.Stopwatch.StartNew(); while(f.CurrentPage!=i&&sw.ElapsedMilliseconds<5000){Application.DoEvents();Thread.Sleep(1);} Pump(350); return f.CurrentPage==i; };
    bool all=true; for(int r=0;r<3;r++) for(int i=0;i<7;i++) all&=go(i);
    Ok(all,"every tab opens, 3 rounds");
    // rapid clicking: final click must win
    int[] seq={2,4,0,3,5,1,6,2,4,3,0,5}; foreach(int i in seq){ f.Navigate(i); Pump(15);} Pump(1500);
    Ok(f.CurrentPage==5,"rapid clicks: last click wins (page="+f.CurrentPage+")");
    // data change then return -> page must show new data (students grid count)
    go(2);
    Database.Enroll(new Student{FullName="Zed",FatherName="Q",Phone="0799000111"},a,DateTime.Today,100,0,"USD",0,"",out ex);
    go(0); go(2);
    DataGridView grid=null; Action<Control> find=null; find=c=>{ foreach(Control k in c.Controls){ if(k is DataGridView && k.Visible) grid=(DataGridView)k; find(k);} }; find(f);
    Ok(grid!=null && grid.RowCount==Database.GetStudents().Count,"students grid shows new student after change (rows="+(grid==null?-1:grid.RowCount)+" db="+Database.GetStudents().Count+")");
    // languages / rebuild
    foreach(var lang in new[]{"ps-AF","en","fa-AF"}){ AppConfig.SetLanguage(lang); var m2=new MainForm(); m2.Location=new Point(0,0); m2.Size=new Size(1320,800); m2.Show(); Pump(300); bool ok2=true; for(int i=0;i<7;i++) { m2.Navigate(i); var sw=System.Diagnostics.Stopwatch.StartNew(); while(m2.CurrentPage!=i&&sw.ElapsedMilliseconds<5000){Application.DoEvents();Thread.Sleep(1);} ok2&=m2.CurrentPage==i; Pump(120);} Ok(ok2,"all tabs open in "+lang); m2.Close(); m2.Dispose(); }
    f.Close();
    Console.WriteLine("passed="+pass+" failed="+fail); Environment.Exit(fail);
  }
}
