using System; using System.Diagnostics; using System.Drawing; using System.Drawing.Drawing2D; using System.Drawing.Imaging; using System.Windows.Forms;
using CourseStudentRegistration.UI; using CourseStudentRegistration.Services;
class PaintBench {
  static double T(Action a, int n){ a(); Stopwatch s=Stopwatch.StartNew(); for(int i=0;i<n;i++) a(); return s.Elapsed.TotalMilliseconds/n; }
  static void Main(){
    Application.EnableVisualStyles(); FontManager.Load();
    Bitmap src = new Bitmap(1408, 896, PixelFormat.Format32bppPArgb);
    using (Graphics g = Graphics.FromImage(src)) g.Clear(Color.LightBlue);
    Bitmap dst = new Bitmap(1060, 700, PixelFormat.Format32bppPArgb);
    Graphics gd = Graphics.FromImage(dst);
    Rectangle sr = new Rectangle(300, 40, 1060, 700);
    double a1 = T(delegate { GraphicsState st=gd.Save(); gd.InterpolationMode=InterpolationMode.NearestNeighbor; gd.PixelOffsetMode=PixelOffsetMode.Half; using(ImageAttributes ia=new ImageAttributes()){ ia.SetWrapMode(WrapMode.TileFlipXY); gd.DrawImage(src,new Rectangle(0,0,sr.Width,sr.Height),sr.X,sr.Y,sr.Width,sr.Height,GraphicsUnit.Pixel,ia);} gd.Restore(st); },20);
    double a2 = T(delegate { gd.DrawImage(src,new Rectangle(0,0,sr.Width,sr.Height),sr,GraphicsUnit.Pixel); },20);
    double a3 = T(delegate { GraphicsState st=gd.Save(); gd.InterpolationMode=InterpolationMode.NearestNeighbor; gd.PixelOffsetMode=PixelOffsetMode.Half; gd.DrawImage(src,new Rectangle(0,0,sr.Width,sr.Height),sr.X,sr.Y,sr.Width,sr.Height,GraphicsUnit.Pixel); gd.Restore(st); },20);
    Console.WriteLine("Backdrop 1060x700: current(ImageAttributes)="+a1.ToString("0.0")+"ms  plain src-rect="+a2.ToString("0.0")+"ms  plain+nearest="+a3.ToString("0.0")+"ms");
    Rectangle card = new Rectangle(0,0,1000,520);
    double c1 = T(delegate { Glass.DrawCard(gd, card, Theme.Radius); },20);
    gd.SetClip(new Rectangle(10,10,200,44));
    double c2 = T(delegate { Glass.DrawCard(gd, card, Theme.Radius); },20);
    gd.ResetClip();
    Console.WriteLine("Glass.DrawCard 1000x520: unclipped="+c1.ToString("0.0")+"ms  clipped to a 200x44 child="+c2.ToString("0.0")+"ms");
    SidebarPanel sp = new SidebarPanel{Width=268,Height=800};
    Bitmap sb = new Bitmap(268,800,PixelFormat.Format32bppPArgb); Graphics gs = Graphics.FromImage(sb);
    double s1 = T(delegate { sp.DrawBackground(gs); },20);
    gs.SetClip(new Rectangle(0,200,268,54));
    double s2 = T(delegate { sp.DrawBackground(gs); },20);
    Console.WriteLine("Sidebar background: full="+s1.ToString("0.0")+"ms  clipped to one nav item="+s2.ToString("0.0")+"ms");
    // alpha snapshot draw (new in-window transition)
    Bitmap snap = new Bitmap(1060,700,PixelFormat.Format32bppPArgb);
    ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = 0.5f;
    double t1 = T(delegate { using(ImageAttributes ia=new ImageAttributes()){ ia.SetColorMatrix(cm); gd.DrawImage(snap,new Rectangle(0,-8,1060,700),0,0,1060,700,GraphicsUnit.Pixel,ia);} },20);
    Console.WriteLine("alpha snapshot draw 1060x700: "+t1.ToString("0.0")+"ms");
  }
}
