using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LocalShot
{
    enum ToolKind
    {
        None,
        Pen,
        Arrow,
        Line,
        Rect,
        Text,
        Step,
        Pixel
    }

    enum DragKind
    {
        None,
        Select,
        Move,
        Resize,
        Shape
    }

    sealed class CaptureOverlay : Form
    {
        const int Grip = 8;
        const int MinSide = 4;
        const int Gap = 8;
        const byte DimAlpha = 120;

        readonly List<Annotation> items = new List<Annotation>();
        readonly Panel bar = new Panel();
        readonly TextBox editor = new TextBox();
        readonly Font textFont;
        readonly Font stepFont;
        readonly Font labelFont;
        readonly Dictionary<ToolKind, Button> toolButtons = new Dictionary<ToolKind, Button>();
        readonly ToolTip tips = new ToolTip();

        Snapshot shot;
        Rectangle screenBounds;
        Rectangle[] monitors = new Rectangle[0];
        Rectangle selection;
        Rectangle rubber;
        Rectangle startSelection;
        Rectangle prevLive;
        Point dragStart;
        Point barAnchor;
        DragKind dragKind;
        int resizeMask;
        int nextStep = 1;
        ToolKind tool = ToolKind.None;
        bool hasSelection;
        bool dragging;
        bool acting;
        Annotation preview;
        int lastEnterTick;
        int suppressCopyUntil;

        public event Action<string> Saved;
        public event Action<string> Failed;
        public event Action EditingChanged;

        public CaptureOverlay()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            BackColor = Color.Black;
            Cursor = Cursors.Cross;
            TopMost = true;
            KeyPreview = true;
            AutoScaleMode = AutoScaleMode.None;
            Text = "LocalShot";

            float scale = 1f;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
            {
                if (g.DpiX > 96f)
                    scale = g.DpiX / 96f;
            }
            textFont = new Font("Segoe UI", 18f, FontStyle.Bold, GraphicsUnit.Pixel);
            stepFont = new Font("Segoe UI", 14f, FontStyle.Bold, GraphicsUnit.Pixel);
            labelFont = new Font("Segoe UI", 12f * scale, FontStyle.Regular, GraphicsUnit.Pixel);

            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.AutoSize = true;
            flow.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            flow.WrapContents = false;
            flow.BackColor = Color.FromArgb(32, 32, 32);
            flow.Margin = new Padding(0);
            flow.Controls.Add(ToolButton(ToolKind.Pen, "pen.png", "Карандаш", scale));
            flow.Controls.Add(ToolButton(ToolKind.Arrow, "arrow.png", "Стрелка", scale));
            flow.Controls.Add(ToolButton(ToolKind.Line, "line.png", "Линия", scale));
            flow.Controls.Add(ToolButton(ToolKind.Rect, "rect.png", "Рамка", scale));
            flow.Controls.Add(ToolButton(ToolKind.Text, "text.png", "Текст", scale));
            flow.Controls.Add(ToolButton(ToolKind.Step, "step.png", "Номер", scale));
            flow.Controls.Add(ToolButton(ToolKind.Pixel, "pixel.png", "Пиксели (скрыть)", scale));
            Button undo = MakeButton(null, "Отменить (Ctrl+Z)", scale, delegate { Undo(); });
            undo.Text = "↶";
            undo.ForeColor = Color.White;
            undo.Font = new Font("Segoe UI Symbol", 16f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            flow.Controls.Add(undo);
            flow.Controls.Add(MakeButton("copy.png", "Копировать (Enter, Ctrl+C)", scale, delegate { CopyAndClose(); }));
            flow.Controls.Add(MakeButton("save.png", "Сохранить в «Изображения\\Screenshots» (Ctrl+S)", scale, delegate { SaveAndClose(); }));
            flow.Controls.Add(MakeButton("cancel.png", "Закрыть (Esc)", scale, delegate { CloseCapture(); }));

            bar.AutoSize = true;
            bar.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            bar.BackColor = flow.BackColor;
            bar.Padding = new Padding(4);
            bar.Visible = false;
            bar.Controls.Add(flow);
            Controls.Add(bar);

            editor.Visible = false;
            editor.Font = textFont;
            editor.BorderStyle = BorderStyle.FixedSingle;
            editor.BackColor = Color.FromArgb(20, 20, 20);
            editor.ForeColor = Color.White;
            editor.Width = 240;
            editor.KeyDown += EditorKeyDown;
            editor.VisibleChanged += delegate
            {
                Action handler = EditingChanged;
                if (handler != null)
                    handler();
            };
            Controls.Add(editor);

            Bounds = SystemInformation.VirtualScreen;
        }

        public bool IsEditingText
        {
            get { return editor.Visible; }
        }

        public void Open()
        {
            if (Visible || acting)
                return;
            Rectangle screen = SystemInformation.VirtualScreen;
            Snapshot fresh = Snapshot.Capture(screen, DimAlpha);
            if (fresh == null)
            {
                RaiseFailed("Не удалось снять экран");
                return;
            }
            ReleaseSnapshot();
            shot = fresh;
            screenBounds = screen;
            monitors = MonitorRects(screen);

            ClearItems();
            preview = null;
            hasSelection = false;
            dragging = false;
            dragKind = DragKind.None;
            prevLive = Rectangle.Empty;
            tool = ToolKind.None;
            Highlight();
            editor.Visible = false;
            editor.Text = "";
            bar.Visible = false;
            Cursor = Cursors.Cross;

            Bounds = screen;
            Show();
            SetWindowPos(Handle, HwndTopmost, screen.X, screen.Y, screen.Width, screen.Height, SwpShowWindow);
            ForceForeground(Handle);
            Activate();
            Focus();
        }

        // ---------- Клавиши: приходят из хука (HandleKey) или, если хука нет, через KeyDown ----------

        public void HandleKey(HookKey key)
        {
            if (!Visible)
                return;
            switch (key)
            {
                case HookKey.Escape:
                    DoEscape();
                    break;
                case HookKey.Enter:
                    DoEnter();
                    break;
                case HookKey.Undo:
                    if (!editor.Visible)
                        Undo();
                    break;
                case HookKey.Copy:
                    if (!editor.Visible)
                        CopyAndClose();
                    break;
                case HookKey.Save:
                    if (!editor.Visible)
                        SaveAndClose();
                    break;
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            HookKey key;
            bool handled = true;
            if (e.KeyCode == Keys.Escape && !e.Control && !e.Alt)
                key = HookKey.Escape;
            else if (e.KeyCode == Keys.Enter && !e.Control && !e.Alt)
                key = HookKey.Enter;
            else if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.Z && !editor.Visible)
                key = HookKey.Undo;
            else if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.C && !editor.Visible)
                key = HookKey.Copy;
            else if (e.Control && !e.Shift && !e.Alt && e.KeyCode == Keys.S && !editor.Visible)
                key = HookKey.Save;
            else
            {
                key = HookKey.Print;
                handled = false;
            }
            if (handled)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
                HandleKey(key);
                return;
            }
            base.OnKeyDown(e);
        }

        void DoEscape()
        {
            if (editor.Visible)
            {
                CancelText();
                return;
            }
            if (dragging && dragKind == DragKind.Shape)
            {
                CancelShape();
                return;
            }
            CloseCapture();
        }

        void DoEnter()
        {
            if (acting)
                return;
            int now = Environment.TickCount;
            if (unchecked(now - lastEnterTick) < 60)
                return;
            lastEnterTick = now;
            if (editor.Visible)
            {
                CommitText();
                suppressCopyUntil = Environment.TickCount + 400;
                return;
            }
            if (unchecked(Environment.TickCount - suppressCopyUntil) < 0)
                return;
            CopyAndClose();
        }

        public void Undo()
        {
            if (!Visible || editor.Visible)
                return;
            if (dragging && dragKind == DragKind.Shape)
            {
                CancelShape();
                return;
            }
            if (items.Count == 0)
                return;
            Annotation last = items[items.Count - 1];
            items.RemoveAt(items.Count - 1);
            last.Release();
            int maxStep = 0;
            for (int i = 0; i < items.Count; i++)
            {
                StepAnnotation step = items[i] as StepAnnotation;
                if (step != null && step.Number > maxStep)
                    maxStep = step.Number;
            }
            nextStep = maxStep + 1;
            if (hasSelection)
                Repaint(selection);
        }

        void CancelShape()
        {
            dragging = false;
            if (preview != null)
                preview.Release();
            preview = null;
            dragKind = DragKind.None;
            Touch(Rectangle.Empty);
            prevLive = Rectangle.Empty;
        }

        // ---------- Окно ----------

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void SetVisibleCore(bool value)
        {
            if (value)
                Bounds = SystemInformation.VirtualScreen;
            base.SetVisibleCore(value);
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00000008; // WS_EX_TOPMOST
                cp.ExStyle |= 0x00000080; // WS_EX_TOOLWINDOW: не в Alt+Tab и не на панели задач
                return cp;
            }
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Кто-то перехватил фокус (уведомление, другое «поверх всех»): возвращаем окно наверх.
            if (Visible && !acting)
                SetWindowPos(Handle, HwndTopmost, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoActivate);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                CloseCapture();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            ClearItems();
            ReleaseSnapshot();
            base.OnFormClosed(e);
        }

        // ---------- Мышь ----------

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (shot == null)
                return;
            if (e.Button == MouseButtons.Right)
            {
                if (dragging && dragKind == DragKind.Shape)
                    CancelShape();
                else if (!dragging && !hasSelection)
                    CloseCapture();
                return;
            }
            if (e.Button != MouseButtons.Left)
                return;
            if (!editor.Focused)
                Focus();
            Point p = ClampClient(e.Location);
            int edge = hasSelection && tool == ToolKind.None ? EdgeAt(p) : 0;
            bool inside = hasSelection && (selection.Contains(p) || edge != 0);

            if (!inside)
            {
                // С выбранным инструментом клик мимо области ничего не стирает.
                if (hasSelection && tool != ToolKind.None)
                    return;
                if (editor.Visible)
                    CancelText();
                if (hasSelection)
                    prevLive = Decorated(selection);
                dragKind = DragKind.Select;
                dragStart = p;
                dragging = true;
                hasSelection = false;
                rubber = new Rectangle(p.X, p.Y, 0, 0);
                ClearItems();
                preview = null;
                nextStep = 1;
                bar.Visible = false;
                Touch(rubber);
                return;
            }

            if (tool == ToolKind.None)
            {
                startSelection = selection;
                dragStart = p;
                dragging = true;
                resizeMask = edge;
                dragKind = edge != 0 ? DragKind.Resize : DragKind.Move;
                bar.Visible = false;
                return;
            }

            if (!selection.Contains(p))
                return;

            if (tool == ToolKind.Step)
            {
                items.Add(new StepAnnotation(p, nextStep, stepFont));
                nextStep++;
                Repaint(new Rectangle(p.X - 24, p.Y - 24, 48, 48));
                return;
            }
            if (tool == ToolKind.Text)
            {
                BeginText(p);
                return;
            }

            if (editor.Visible)
                CommitText();
            dragKind = DragKind.Shape;
            dragStart = RectUtil.ClampPoint(p, selection);
            dragging = true;
            if (tool == ToolKind.Pen)
            {
                PenAnnotation pen = new PenAnnotation();
                pen.Add(dragStart);
                preview = pen;
            }
            else
                preview = null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            Point p = ClampClient(e.Location);
            if (!dragging)
            {
                UpdateCursor(p);
                return;
            }
            if (dragKind == DragKind.Select)
            {
                rubber = RectUtil.Clamp(RectUtil.FromPoints(dragStart, p), ClientSize);
                Touch(Decorated(rubber));
            }
            else if (dragKind == DragKind.Move)
            {
                selection = RectUtil.ClampMove(new Rectangle(
                    startSelection.X + p.X - dragStart.X,
                    startSelection.Y + p.Y - dragStart.Y,
                    startSelection.Width,
                    startSelection.Height), ClientSize);
                Touch(Decorated(selection));
            }
            else if (dragKind == DragKind.Resize)
            {
                Rectangle next = RectUtil.Clamp(ResizeRect(startSelection, p, resizeMask), ClientSize);
                if (next.Width >= MinSide && next.Height >= MinSide)
                {
                    selection = next;
                    Touch(Decorated(selection));
                }
            }
            else if (dragKind == DragKind.Shape)
            {
                Point end = RectUtil.ClampPoint(p, selection);
                if (tool == ToolKind.Pen)
                {
                    PenAnnotation pen = preview as PenAnnotation;
                    if (pen == null)
                    {
                        pen = new PenAnnotation();
                        pen.Add(dragStart);
                        preview = pen;
                    }
                    pen.Add(end);
                    Touch(pen.Bounds());
                }
                else
                {
                    if (preview != null)
                        preview.Release();
                    preview = new ShapeAnnotation(ShapeOf(tool), dragStart, end);
                    Touch(RectUtil.FromPoints(dragStart, end));
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left)
                return;
            dragging = false;
            barAnchor = ClampClient(e.Location);
            if (dragKind == DragKind.Select)
            {
                Rectangle r = RectUtil.Clamp(RectUtil.FromPoints(dragStart, ClampClient(e.Location)), ClientSize);
                if (r.Width < MinSide || r.Height < MinSide)
                {
                    // Просто клик без протяжки — снимок всего монитора под курсором.
                    r = MonitorAt(ClampClient(e.Location));
                }
                selection = r;
                hasSelection = true;
                Touch(Decorated(selection));
                PositionBar();
            }
            else if (dragKind == DragKind.Move || dragKind == DragKind.Resize)
            {
                Touch(Decorated(selection));
                PositionBar();
            }
            else if (dragKind == DragKind.Shape)
            {
                if (preview != null && preview.IsBigEnough())
                    items.Add(preview);
                else if (preview != null)
                    preview.Release();
                preview = null;
                Touch(Rectangle.Empty);
            }
            preview = null;
            dragKind = DragKind.None;
            prevLive = Rectangle.Empty;
            UpdateCursor(ClampClient(e.Location));
        }

        // ---------- Отрисовка ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            Rectangle clip = e.ClipRectangle;
            if (shot == null)
            {
                g.Clear(Color.Black);
                return;
            }
            Rectangle region;
            bool show;
            if (dragging && dragKind == DragKind.Select)
            {
                region = rubber;
                show = region.Width > 1 && region.Height > 1;
            }
            else
            {
                region = selection;
                show = hasSelection && region.Width > 1 && region.Height > 1;
            }

            IntPtr hdc = g.GetHdc();
            try
            {
                BitBlt(hdc, clip.X, clip.Y, clip.Width, clip.Height, shot.DimmedDc, clip.X, clip.Y, SrcCopy);
                if (show)
                {
                    Rectangle inter = Rectangle.Intersect(clip, region);
                    if (inter.Width > 0 && inter.Height > 0)
                        BitBlt(hdc, inter.X, inter.Y, inter.Width, inter.Height, shot.SourceDc, inter.X, inter.Y, SrcCopy);
                }
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
            if (!show)
                return;

            g.SetClip(region, CombineMode.Intersect);
            DrawList(g);
            if (preview != null)
                preview.Draw(g, shot);
            g.ResetClip();
            g.SetClip(clip);

            Rectangle border = region;
            border.Width -= 1;
            border.Height -= 1;
            using (Pen black = new Pen(Color.Black, 1f))
            using (Pen white = new Pen(Color.White, 1f))
            {
                g.DrawRectangle(black, border);
                Rectangle inner = border;
                inner.Inflate(-1, -1);
                if (inner.Width > 0 && inner.Height > 0)
                    g.DrawRectangle(white, inner);
                if (tool == ToolKind.None && !(dragging && dragKind == DragKind.Select))
                {
                    foreach (Point corner in Corners(region))
                    {
                        Rectangle knob = new Rectangle(corner.X - 3, corner.Y - 3, 7, 7);
                        g.FillRectangle(Brushes.White, knob);
                        g.DrawRectangle(black, knob);
                    }
                }
            }
            DrawSizeLabel(g, region);
        }

        void DrawSizeLabel(Graphics g, Rectangle region)
        {
            Rectangle box = LabelRect(region);
            using (Brush back = new SolidBrush(Color.FromArgb(200, 20, 20, 20)))
                g.FillRectangle(back, box);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            TextRenderer.DrawText(g, SizeText(region), labelFont, box, Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }

        static string SizeText(Rectangle r)
        {
            return r.Width + " × " + r.Height;
        }

        Rectangle LabelRect(Rectangle region)
        {
            Size text = TextRenderer.MeasureText("00000 × 00000", labelFont, Size.Empty, TextFormatFlags.NoPadding);
            int w = text.Width + 10;
            int h = text.Height + 4;
            Rectangle monitor = MonitorFor(region);
            int x = region.Left;
            int y = region.Top - h - 4;
            if (y < monitor.Top)
                y = region.Top + 4;
            if (y < monitor.Top)
                y = monitor.Top + 4;
            if (x < monitor.Left)
                x = monitor.Left + 4;
            if (x + w > monitor.Right)
                x = monitor.Right - w - 4;
            Rectangle box = new Rectangle(x, y, w, h);
            // Панель кнопок встала над рамкой — подпись уходит внутрь, чтобы её не закрыло.
            if (bar.Visible && box.IntersectsWith(bar.Bounds))
                box.Y = Math.Max(region.Top + 4, monitor.Top + 4);
            return box;
        }

        static Point[] Corners(Rectangle r)
        {
            return new Point[]
            {
                new Point(r.Left, r.Top),
                new Point(r.Right - 1, r.Top),
                new Point(r.Left, r.Bottom - 1),
                new Point(r.Right - 1, r.Bottom - 1)
            };
        }

        // Область рамки вместе с ручками и подписью размера — всё, что нужно перерисовать.
        Rectangle Decorated(Rectangle r)
        {
            if (r.Width <= 0 || r.Height <= 0)
                return r;
            Rectangle area = r;
            area.Inflate(6, 6);
            return Rectangle.Union(area, LabelRect(r));
        }

        void Touch(Rectangle area)
        {
            bool has = area.Width > 0 && area.Height > 0;
            bool had = prevLive.Width > 0 && prevLive.Height > 0;
            Rectangle dirty;
            if (has && had)
                dirty = Rectangle.Union(area, prevLive);
            else if (had)
                dirty = prevLive;
            else if (has)
                dirty = area;
            else
                return;
            prevLive = has ? area : Rectangle.Empty;
            Repaint(dirty);
        }

        void Repaint(Rectangle area)
        {
            area.Inflate(24, 24);
            area = Rectangle.Intersect(area, ClientRectangle);
            if (area.Width > 0 && area.Height > 0)
                Invalidate(area);
        }

        void DrawList(Graphics g)
        {
            for (int i = 0; i < items.Count; i++)
            {
                ShapeAnnotation shape = items[i] as ShapeAnnotation;
                if (shape != null && shape.Kind == ShapeKind.Pixel)
                    shape.Draw(g, shot);
            }
            for (int i = 0; i < items.Count; i++)
            {
                ShapeAnnotation shape = items[i] as ShapeAnnotation;
                if (shape != null && shape.Kind == ShapeKind.Pixel)
                    continue;
                items[i].Draw(g, shot);
            }
        }

        // ---------- Действия ----------

        Bitmap Render()
        {
            Rectangle region = RectUtil.Clamp(selection, shot.Size);
            if (region.Width < 1 || region.Height < 1)
                return null;
            Bitmap source = shot.Bitmap;
            if (source == null)
                return null;
            Bitmap result = new Bitmap(region.Width, region.Height);
            using (Graphics g = Graphics.FromImage(result))
            {
                g.DrawImage(source, new Rectangle(0, 0, region.Width, region.Height), region, GraphicsUnit.Pixel);
                g.TranslateTransform(-region.X, -region.Y);
                g.SetClip(region);
                DrawList(g);
            }
            return result;
        }

        void CopyAndClose()
        {
            if (!hasSelection || shot == null || acting)
                return;
            if (editor.Visible)
                CommitText();
            acting = true;
            Bitmap image = null;
            try
            {
                image = Render();
                if (image == null)
                    return;
                // Окно прячем сразу, кодирование PNG и запись в буфер идут уже после.
                CloseCapture();
                if (!ClipboardImage.SetImage(image, Handle))
                    RaiseFailed("Не удалось положить снимок в буфер обмена");
            }
            catch (Exception ex)
            {
                Log.Write("Copy: " + ex);
                RaiseFailed("Ошибка копирования: " + ex.Message);
            }
            finally
            {
                if (image != null)
                    image.Dispose();
                acting = false;
            }
        }

        void SaveAndClose()
        {
            if (!hasSelection || shot == null || acting)
                return;
            if (editor.Visible)
                CommitText();
            acting = true;
            Bitmap image = null;
            try
            {
                image = Render();
                if (image == null)
                    return;
                CloseCapture();
                string path = ClipboardImage.SavePng(image);
                Action<string> handler = Saved;
                if (handler != null)
                    handler(path);
            }
            catch (Exception ex)
            {
                Log.Write("Save: " + ex);
                RaiseFailed("Не удалось сохранить: " + ex.Message);
            }
            finally
            {
                if (image != null)
                    image.Dispose();
                acting = false;
            }
        }

        void RaiseFailed(string message)
        {
            Log.Write(message);
            Action<string> handler = Failed;
            if (handler != null)
                handler(message);
        }

        void CloseCapture()
        {
            editor.Visible = false;
            editor.Text = "";
            bar.Visible = false;
            hasSelection = false;
            dragging = false;
            dragKind = DragKind.None;
            preview = null;
            prevLive = Rectangle.Empty;
            Hide();
            ClearItems();
            ReleaseSnapshot();
        }

        void ClearItems()
        {
            for (int i = 0; i < items.Count; i++)
                items[i].Release();
            items.Clear();
        }

        void ReleaseSnapshot()
        {
            if (shot != null)
            {
                shot.Dispose();
                shot = null;
            }
        }

        // ---------- Текст ----------

        void BeginText(Point p)
        {
            if (editor.Visible)
                CommitText();
            int room = selection.Right - p.X;
            room = Math.Max(60, Math.Min(360, room));
            editor.Width = room;
            editor.Location = p;
            editor.Text = "";
            editor.Visible = true;
            editor.BringToFront();
            editor.Focus();
        }

        void CommitText()
        {
            string text = editor.Text.Trim();
            Point origin = editor.Location;
            editor.Visible = false;
            editor.Text = "";
            if (text.Length > 0)
            {
                items.Add(new TextAnnotation(text, origin, textFont));
                Size size = TextRenderer.MeasureText(text, textFont);
                Repaint(new Rectangle(origin, size));
            }
            Focus();
        }

        void CancelText()
        {
            editor.Visible = false;
            editor.Text = "";
            Focus();
        }

        void EditorKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                DoEnter();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                CancelText();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        // ---------- Панель кнопок ----------

        void SetTool(ToolKind next)
        {
            tool = tool == next ? ToolKind.None : next;
            if (tool != ToolKind.Text && editor.Visible)
                CommitText();
            Highlight();
            Cursor = tool == ToolKind.None ? Cursors.Default : Cursors.Cross;
            if (hasSelection)
                Repaint(Decorated(selection));
            Focus();
        }

        void Highlight()
        {
            foreach (KeyValuePair<ToolKind, Button> pair in toolButtons)
                pair.Value.BackColor = pair.Key == tool ? Color.FromArgb(196, 69, 54) : Color.FromArgb(58, 58, 58);
        }

        // Панель встаёт у того угла выделения, где отпустили мышь: протянули вправо-вниз — под рамкой справа,
        // влево-вверх — над рамкой слева. Снаружи — только если целиком помещается на том же мониторе;
        // иначе (выделен весь экран или почти весь) — внутрь, рядом с курсором.
        void PositionBar()
        {
            if (!hasSelection)
            {
                bar.Visible = false;
                return;
            }
            Size size = bar.PreferredSize;
            Rectangle monitor = MonitorFor(selection);
            Rectangle sel = selection;
            Point a = RectUtil.ClampPoint(barAnchor, sel);
            bool right = a.X * 2 >= sel.Left + sel.Right;
            bool bottom = a.Y * 2 >= sel.Top + sel.Bottom;

            int alongX = right ? a.X - size.Width : a.X;
            int alongY = bottom ? a.Y - size.Height : a.Y;
            Point below = new Point(alongX, sel.Bottom + Gap);
            Point above = new Point(alongX, sel.Top - size.Height - Gap);
            Point rightSide = new Point(sel.Right + Gap, alongY);
            Point leftSide = new Point(sel.Left - size.Width - Gap, alongY);
            Point[] outside = bottom
                ? new Point[] { below, above, right ? rightSide : leftSide, right ? leftSide : rightSide }
                : new Point[] { above, below, right ? rightSide : leftSide, right ? leftSide : rightSide };

            for (int i = 0; i < outside.Length; i++)
            {
                Point spot = outside[i];
                if (i < 2)
                    spot.X = Clamp(spot.X, monitor.Left + Gap, monitor.Right - size.Width - Gap);
                else
                    spot.Y = Clamp(spot.Y, monitor.Top + Gap, monitor.Bottom - size.Height - Gap);
                Rectangle box = new Rectangle(spot, size);
                if (monitor.Contains(box) && !box.IntersectsWith(sel))
                {
                    ShowBar(spot);
                    return;
                }
            }

            Rectangle visible = Rectangle.Intersect(sel, monitor);
            if (visible.Width <= 0 || visible.Height <= 0)
                visible = monitor;
            int x = right ? a.X - size.Width - Gap * 2 : a.X + Gap * 2;
            int y = bottom ? a.Y - size.Height - Gap * 2 : a.Y + Gap * 2;
            x = Clamp(x, visible.Left + Gap, visible.Right - size.Width - Gap);
            y = Clamp(y, visible.Top + Gap, visible.Bottom - size.Height - Gap);
            x = Clamp(x, monitor.Left, monitor.Right - size.Width);
            y = Clamp(y, monitor.Top, monitor.Bottom - size.Height);
            ShowBar(new Point(x, y));
        }

        void ShowBar(Point location)
        {
            bar.Location = location;
            bar.Visible = true;
            bar.BringToFront();
            Repaint(Decorated(selection));
        }

        static int Clamp(int value, int min, int max)
        {
            if (max < min)
                return min;
            return Math.Max(min, Math.Min(max, value));
        }

        // ---------- Мониторы (в координатах окна) ----------

        static Rectangle[] MonitorRects(Rectangle virtualScreen)
        {
            Screen[] screens = Screen.AllScreens;
            Rectangle[] result = new Rectangle[screens.Length];
            for (int i = 0; i < screens.Length; i++)
            {
                Rectangle b = screens[i].Bounds;
                result[i] = new Rectangle(b.X - virtualScreen.X, b.Y - virtualScreen.Y, b.Width, b.Height);
            }
            return result;
        }

        Rectangle MonitorFor(Rectangle r)
        {
            Rectangle best = Rectangle.Empty;
            long bestArea = -1;
            for (int i = 0; i < monitors.Length; i++)
            {
                Rectangle inter = Rectangle.Intersect(monitors[i], r);
                long area = inter.Width > 0 && inter.Height > 0 ? (long)inter.Width * inter.Height : 0;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = monitors[i];
                }
            }
            if (bestArea <= 0)
                return MonitorAt(new Point(r.X + r.Width / 2, r.Y + r.Height / 2));
            return best;
        }

        Rectangle MonitorAt(Point p)
        {
            for (int i = 0; i < monitors.Length; i++)
            {
                if (monitors[i].Contains(p))
                    return monitors[i];
            }
            return monitors.Length > 0 ? monitors[0] : ClientRectangle;
        }

        // ---------- Вспомогательное ----------

        int EdgeAt(Point p)
        {
            Rectangle r = selection;
            bool l = Math.Abs(p.X - r.Left) <= Grip && p.Y >= r.Top - Grip && p.Y <= r.Bottom + Grip;
            bool right = Math.Abs(p.X - r.Right) <= Grip && p.Y >= r.Top - Grip && p.Y <= r.Bottom + Grip;
            bool t = Math.Abs(p.Y - r.Top) <= Grip && p.X >= r.Left - Grip && p.X <= r.Right + Grip;
            bool b = Math.Abs(p.Y - r.Bottom) <= Grip && p.X >= r.Left - Grip && p.X <= r.Right + Grip;
            int mask = 0;
            if (l) mask |= 1;
            if (right) mask |= 2;
            if (t) mask |= 4;
            if (b) mask |= 8;
            return mask;
        }

        void UpdateCursor(Point p)
        {
            Cursor next;
            if (!hasSelection)
                next = Cursors.Cross;
            else if (tool != ToolKind.None)
                next = selection.Contains(p) ? Cursors.Cross : Cursors.Default;
            else
            {
                int edge = EdgeAt(p);
                if (edge == 5 || edge == 10)
                    next = Cursors.SizeNWSE;
                else if (edge == 6 || edge == 9)
                    next = Cursors.SizeNESW;
                else if (edge == 1 || edge == 2)
                    next = Cursors.SizeWE;
                else if (edge == 4 || edge == 8)
                    next = Cursors.SizeNS;
                else if (selection.Contains(p))
                    next = Cursors.SizeAll;
                else
                    next = Cursors.Cross;
            }
            if (Cursor != next)
                Cursor = next;
        }

        static Rectangle ResizeRect(Rectangle start, Point p, int mask)
        {
            int x = start.X;
            int y = start.Y;
            int right = start.Right;
            int bottom = start.Bottom;
            if ((mask & 1) != 0)
                x = p.X;
            if ((mask & 2) != 0)
                right = p.X;
            if ((mask & 4) != 0)
                y = p.Y;
            if ((mask & 8) != 0)
                bottom = p.Y;
            return RectUtil.FromPoints(new Point(x, y), new Point(right, bottom));
        }

        // Правая/нижняя граница допускается включительно, чтобы можно было выделить экран до последнего пикселя.
        Point ClampClient(Point p)
        {
            int x = Math.Max(0, Math.Min(ClientSize.Width, p.X));
            int y = Math.Max(0, Math.Min(ClientSize.Height, p.Y));
            return new Point(x, y);
        }

        static ShapeKind ShapeOf(ToolKind kind)
        {
            if (kind == ToolKind.Line) return ShapeKind.Line;
            if (kind == ToolKind.Rect) return ShapeKind.Rect;
            if (kind == ToolKind.Pixel) return ShapeKind.Pixel;
            return ShapeKind.Arrow;
        }

        Button ToolButton(ToolKind kind, string file, string tip, float scale)
        {
            Button button = MakeButton(file, tip, scale, delegate { SetTool(kind); });
            toolButtons[kind] = button;
            return button;
        }

        Button MakeButton(string file, string tip, float scale, EventHandler click)
        {
            Button button = new Button();
            button.Text = "";
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.BackColor = Color.FromArgb(58, 58, 58);
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(80, 80, 80);
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(110, 110, 110);
            int side = (int)(36 * scale);
            button.Size = new Size(side, side);
            button.Margin = new Padding(2);
            button.TabStop = false;
            button.Cursor = Cursors.Hand;
            button.ImageAlign = ContentAlignment.MiddleCenter;
            if (file != null)
                button.Image = LoadIcon(file);
            tips.SetToolTip(button, tip);
            button.Click += click;
            return button;
        }

        // Иконки вшиты в exe; папка icons рядом — запасной вариант для старых установок.
        static Image LoadIcon(string file)
        {
            try
            {
                Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("LocalShot.icons." + file);
                if (stream == null)
                {
                    string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "icons", file);
                    if (!File.Exists(path))
                        return null;
                    stream = new MemoryStream(File.ReadAllBytes(path));
                }
                using (stream)
                using (Image image = Image.FromStream(stream))
                    return new Bitmap(image);
            }
            catch
            {
                return null;
            }
        }

        static void ForceForeground(IntPtr handle)
        {
            IntPtr foreground = GetForegroundWindow();
            if (foreground == handle)
                return;
            uint ignored;
            uint other = foreground != IntPtr.Zero ? GetWindowThreadProcessId(foreground, out ignored) : 0;
            uint me = GetCurrentThreadId();
            bool attached = other != 0 && other != me && AttachThreadInput(me, other, true);
            try
            {
                BringWindowToTop(handle);
                SetForegroundWindow(handle);
            }
            finally
            {
                if (attached)
                    AttachThreadInput(me, other, false);
            }
        }

        static readonly IntPtr HwndTopmost = new IntPtr(-1);
        const uint SwpNoSize = 0x0001;
        const uint SwpNoMove = 0x0002;
        const uint SwpNoActivate = 0x0010;
        const uint SwpShowWindow = 0x0040;
        const int SrcCopy = 0x00CC0020;

        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        static extern bool AttachThreadInput(uint attach, uint attachTo, bool on);

        [DllImport("kernel32.dll")]
        static extern uint GetCurrentThreadId();

        [DllImport("gdi32.dll")]
        static extern bool BitBlt(IntPtr dest, int x, int y, int width, int height, IntPtr src, int srcX, int srcY, int rop);
    }
}
