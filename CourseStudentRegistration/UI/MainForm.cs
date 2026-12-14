using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using CourseStudentRegistration.Data;
using CourseStudentRegistration.Services;

namespace CourseStudentRegistration.UI
{
    /// <summary>Base class of every page shown in the main window.</summary>
    public abstract class Page : UserControl
    {
        public event Action<int> NavigateRequested;
        public event Action RebuildRequested;

        protected Page()
        {
            DoubleBuffered = true;
            Dock = DockStyle.Fill;
            AutoScroll = true;
            AutoScrollMinSize = new Size(690, 540);
            BackColor = Color.Transparent;
        }

        private SmoothScroller _scroll;

        protected override void OnPaintBackground(PaintEventArgs e) { Backdrop.Paint(e.Graphics, this); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (_scroll == null)
            {
                _scroll = new SmoothScroller(
                    delegate { return -AutoScrollPosition.Y; },
                    delegate { return Math.Max(0, DisplayRectangle.Height - ClientSize.Height); },
                    delegate (float v) { AutoScrollPosition = new Point(-AutoScrollPosition.X, (int)v); }, 90f);
            }
            HandledMouseEventArgs h = e as HandledMouseEventArgs;
            if (_scroll.Wheel(e.Delta)) { if (h != null) h.Handled = true; return; }
            base.OnMouseWheel(e);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Native.ModernScrollbars(this); }
        public abstract void Reload();

        // What the page was last filled with (see MainForm.Show). If neither the data nor the settings changed, coming back to the
        // page needs no database access and no rebuilding of its tables: it is just shown again and its animations are replayed.
        internal long LoadedVersion = -1;
        internal string LoadedKey;

        /// <summary>Starts the entrance animations of tables on this page (called after Reload when the page is opened).</summary>
        public void Entrance() { Play(this, false); }

        /// <summary>The same entrance as after a Reload, for a page that is shown again with unchanged data.</summary>
        public virtual void Replay() { Play(this, true); }

        private static void Play(Control c, bool chips)
        {
            SmoothGrid g = c as SmoothGrid;
            if (g != null) g.Replay();
            ChipBar cb = c as ChipBar;
            if (chips && cb != null) cb.Replay();
            foreach (Control k in c.Controls) Play(k, chips);
        }
        protected void GoTo(int index) { if (NavigateRequested != null) NavigateRequested(index); }
        protected void RebuildAll() { if (RebuildRequested != null) RebuildRequested(); }
        protected IWin32Window Owner { get { return FindForm(); } }
    }

    /// <summary>
    /// Window that shows a picture of the page that was just left, exactly on top of it, while the new page is built underneath.
    /// It then fades and glides away, so the new page appears finished and smoothly instead of building up piece by piece.
    /// Mouse clicks go straight through it. One instance is kept and re-used for every page change (creating a window each time was slow).
    /// </summary>
    public class TransitionForm : Form
    {
        private Bitmap _bmp;
        private readonly Tween _t = new Tween(0);
        private Point _origin;

        public TransitionForm()
        {
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            Opacity = 0.999; DoubleBuffered = true; BackColor = Color.White;
            _t.Ease = Anim.OutCubic;
            _t.Changed = delegate { try { Opacity = Math.Max(0.0, 1.0 - _t.Value); Location = new Point(_origin.X, _origin.Y - (int)(14 * _t.Value)); } catch { } };
            _t.Completed = delegate { Stop(); };
        }

        public bool Running { get { return Visible; } }

        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80 | 0x20; return cp; }   // no activation, tool window, click-through
        }

        /// <summary>Puts the picture exactly over the given screen area. The picture is owned (and later disposed) by this window.</summary>
        public void Cover(Bitmap bmp, Rectangle screenBounds, Form owner)
        {
            _t.Cancel();
            Bitmap old = _bmp; _bmp = bmp; _origin = screenBounds.Location;
            Opacity = 0.999; Bounds = screenBounds;
            if (old != null) old.Dispose();
            if (!Visible) Show(owner); else Invalidate();
        }

        public void Run() { _t.To(1f, 300); }

        /// <summary>Removes the cover at once (end of the fade, or a newer page change arrived).</summary>
        public void Stop()
        {
            _t.Cancel();
            try { if (Visible) Hide(); } catch { }
            if (_bmp != null) { _bmp.Dispose(); _bmp = null; }
        }

        protected override void OnPaintBackground(PaintEventArgs e) { }
        protected override void OnPaint(PaintEventArgs e) { if (_bmp != null) e.Graphics.DrawImageUnscaled(_bmp, 0, 0); }
        protected override void Dispose(bool disposing) { if (disposing) { _t.Cancel(); if (_bmp != null) { _bmp.Dispose(); _bmp = null; } } base.Dispose(disposing); }
    }

    public class MainForm : Form
    {
        public const int PageDashboard = 0, PageEnroll = 1, PageStudents = 2, PageCourses = 3, PagePayments = 4, PageReports = 5, PageSettings = 6;

        private SidebarPanel _side;
        private BackdropPanel _content;
        private SideFooter _footer;
        private readonly List<NavItem> _items = new List<NavItem>();
        private readonly List<Page> _pages = new List<Page>();
        private int _current = -1;

        public MainForm()
        {
            Text = L.T("app_name");
            MinimumSize = new Size(1060, 680);
            Size = new Size(1360, 820);
            StartPosition = FormStartPosition.CenterScreen;
            KeyPreview = true;
            DoubleBuffered = true;
            Icon ic = Logo.WindowIcon(); if (ic != null) Icon = ic;
            Build(PageDashboard);
            KeyDown += OnShortcut;
            Resize += delegate { FitSidebar(); Invalidate(true); };
            FormClosing += delegate { try { BackupService.AutoBackup(); } catch { /* never block closing */ } };
        }

        /// <summary>Narrower menu on small windows, so the page keeps enough room.</summary>
        private void FitSidebar()
        {
            if (_side == null) return;
            int w = (int)((ClientSize.Width < 1200 ? 244 : 268) * Math.Min(1.12f, FontManager.Scale));
            if (_side.Width != w) _side.Width = w;
        }

        private void OnShortcut(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode >= Keys.D1 && e.KeyCode <= Keys.D7) { Navigate(e.KeyCode - Keys.D1); e.Handled = true; }
        }

        private void Build(int pageIndex)
        {
            StopPrewarm();
            SuspendLayout();
            Control[] old = new Control[Controls.Count]; Controls.CopyTo(old, 0);
            foreach (Control c in old) { Controls.Remove(c); c.Dispose(); }
            _items.Clear(); _pages.Clear(); _current = -1;

            bool rtl = L.IsRtl;
            RightToLeft = rtl ? RightToLeft.Yes : RightToLeft.No;
            RightToLeftLayout = false;
            Font = FontManager.Regular(10.5f);
            Text = L.T("app_name");
            BackColor = Theme.Background;

            _content = new BackdropPanel { Dock = DockStyle.Fill, Padding = new Padding(28, 20, 28, 12) };
            _side = new SidebarPanel { Dock = rtl ? DockStyle.Right : DockStyle.Left, Width = (int)(268 * Math.Min(1.12f, FontManager.Scale)) };
            Controls.Add(_content);
            Controls.Add(_side);

            BrandHeader brand = new BrandHeader { Title = L.T("app_name"), Tagline = L.T("tagline"), Dock = DockStyle.Top };
            _footer = new SideFooter { Caption = L.T("dash_rate"), Value = "", Version = L.T("version") + " " + AppConfig.Version, Dock = DockStyle.Bottom };

            string[] names = { "nav_dashboard", "nav_enroll", "nav_students", "nav_courses", "nav_payments", "nav_reports", "nav_settings" };
            IconKind[] icons = { IconKind.Dashboard, IconKind.Enroll, IconKind.Students, IconKind.Courses, IconKind.Payments, IconKind.Reports, IconKind.Settings };
            Page[] pages = { new DashboardPage(), new EnrollPage(), new StudentsPage(), new CoursesPage(), new PaymentsPage(), new ReportsPage(), new SettingsPage() };

            for (int i = names.Length - 1; i >= 0; i--)
            {
                int idx = i;
                NavItem it = new NavItem { Text = L.T(names[i]), Icon = icons[i], Dock = DockStyle.Top, Height = (int)(54 * Math.Max(1f, FontManager.Scale)), RightToLeft = RightToLeft };
                it.Click += delegate { Navigate(idx); };
                _side.Controls.Add(it);
                _items.Insert(0, it);
            }
            _side.Controls.Add(_footer);
            _side.Controls.Add(brand);

            for (int i = 0; i < pages.Length; i++)
            {
                Rtl.Apply(pages[i]);
                pages[i].Visible = false;
                pages[i].NavigateRequested += Navigate;
                pages[i].RebuildRequested += OnRebuild;
                _content.Controls.Add(pages[i]);
                _pages.Add(pages[i]);
            }
            FitSidebar();
            ResumeLayout(true);
            Navigate(pageIndex, false);
        }

        private void OnRebuild()
        {
            int keep = _current;
            BeginInvoke(new Action(delegate { Build(keep < 0 ? PageDashboard : keep); }));
        }

        private TransitionForm _cover;
        private int _navSeq;

        public int CurrentPage { get { return _current; } }

        public void Navigate(int index) { Navigate(index, true); }

        private static string StateKey()
        {
            // anything besides the data that changes what a page shows
            return L.Language + "|" + AppConfig.DisplayCurrency + "|" + FontManager.Scale.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + DateTime.Today.Ticks;
        }

        private static bool IsStale(Page p) { return p.LoadedVersion != Database.DataVersion || p.LoadedKey != StateKey(); }

        /// <summary>
        /// Opens a page. The menu answers at once. When the data has to be read again, that happens on a background thread while the
        /// old page stays visible and usable (so the window never freezes); a newer click simply replaces an older, unfinished one.
        /// </summary>
        public void Navigate(int index, bool animate)
        {
            if (index < 0 || index >= _pages.Count) return;
            int seq = ++_navSeq;
            for (int i = 0; i < _items.Count; i++) _items[i].Active = i == index;

            if (animate && IsStale(_pages[index]) && !Database.IsWarm && IsHandleCreated)
            {
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try { Database.Warm(); } catch { /* the page reads again itself and reports the error */ }
                    try { BeginInvoke(new Action(delegate { Show(index, animate, seq); })); } catch { /* window already closed */ }
                });
                return;
            }
            Show(index, animate, seq);
        }

        private void Show(int index, bool animate, int seq)
        {
            if (seq != _navSeq || IsDisposed || index >= _pages.Count) return;        // a newer click arrived meanwhile

            // 1. take a picture of what is on screen now (the page being left). Clicking quickly never starts a second cover
            //    on top of a half-faded one: then the page simply switches at once.
            bool coverBusy = _cover != null && _cover.Running;
            if (coverBusy) _cover.Stop();
            TransitionForm cover = null;
            if (animate && !coverBusy && _current >= 0 && index != _current && Visible && WindowState != FormWindowState.Minimized && ActiveForm == this)
            {
                try
                {
                    Page old = _pages[_current];
                    Rectangle sb = _content.RectangleToScreen(old.Bounds);
                    if (sb.Width > 40 && sb.Height > 40)
                    {
                        Bitmap bmp = new Bitmap(sb.Width, sb.Height);
                        using (Graphics g = Graphics.FromImage(bmp)) g.CopyFromScreen(sb.Location, Point.Empty, sb.Size);
                        if (_cover == null || _cover.IsDisposed) _cover = new TransitionForm();
                        _cover.Cover(bmp, sb, this);          // covers the page; the new page is prepared behind it
                        cover = _cover;
                    }
                }
                catch { if (_cover != null) _cover.Stop(); cover = null; }
            }

            // 2. build the new page completely
            Page page = _pages[index];
            _content.SuspendLayout();
            for (int i = 0; i < _pages.Count; i++)
            {
                _pages[i].Visible = i == index;
                _items[i].Active = i == index;
            }
            _current = index;
            page.SuspendLayout();
            Anim.StartDelay = animate ? 70 : 0;      // the page's own animations start as the cover fades away
            try
            {
                long version = Database.DataVersion;     // read first: a change made while the page is being filled makes it stale again
                string key = StateKey();
                _footer.Value = Money.RateText(Database.GetRate()); _footer.Invalidate();
                if (page.LoadedVersion != version || page.LoadedKey != key)
                {
                    page.LoadedVersion = -1;
                    page.Reload(); page.Entrance();
                    page.LoadedVersion = version; page.LoadedKey = key;
                }
                else page.Replay();                    // nothing changed: no database access, no rebuild, only the entrance animations
            }
            catch (Exception ex) { Anim.StartDelay = 0; Msg.Error(this, ex.Message); }
            finally { Anim.StartDelay = 0; }
            page.ResumeLayout(true);
            _content.ResumeLayout(true);
            page.Update();

            // 3. let the cover glide away
            if (cover != null) cover.Run();
            page.Focus();
        }

        // ---- preparation in the background of the user's time ----
        // The first visit of a page used to create all its windows (hundreds of controls) at the moment of the click. Shortly after the
        // program starts, the pages that are not shown yet get their windows created one by one while nobody is clicking.
        private System.Windows.Forms.Timer _prewarm;
        private int _prewarmNext;

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ThreadPool.QueueUserWorkItem(delegate { try { Database.Warm(); } catch { } });      // first page change needs no database wait
            StartPrewarm();
        }

        private void StartPrewarm()
        {
            StopPrewarm();
            _prewarmNext = 0;
            _prewarm = new System.Windows.Forms.Timer { Interval = 150 };
            _prewarm.Tick += delegate
            {
                if (_prewarmNext >= _pages.Count || IsDisposed) { StopPrewarm(); return; }
                if (ActiveForm != this || (_cover != null && _cover.Running)) return;           // somebody is busy with the window: wait
                Page p = _pages[_prewarmNext++];
                if (p.Visible || p.IsHandleCreated) return;
                try
                {
                    MethodInfo m = typeof(Control).GetMethod("CreateControl", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null);
                    if (m != null) m.Invoke(p, new object[] { true });      // creates the window handles of the page and all its controls
                }
                catch { /* only an optimisation: the page then creates them when it is opened, as before */ }
            };
            _prewarm.Start();
        }

        private void StopPrewarm()
        {
            if (_prewarm != null) { _prewarm.Stop(); _prewarm.Dispose(); _prewarm = null; }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopPrewarm();
            if (_cover != null) { try { _cover.Close(); _cover.Dispose(); } catch { } _cover = null; }
            base.OnFormClosed(e);
        }
    }
}
