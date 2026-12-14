using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Collections.Generic;

internal sealed class InputShell : Panel {
    private readonly TextBox edit;
    internal InputShell(TextBox input) { DoubleBuffered=true; edit=input; Dock=DockStyle.Fill; Height=44; MinimumSize=new Size(0,44); Margin=new Padding(0,4,12,10); input.BorderStyle=BorderStyle.None; input.Dock=DockStyle.None; input.Margin=Padding.Empty; Controls.Add(input); input.Enter+=delegate { Invalidate(); }; input.Leave+=delegate { Invalidate(); }; }
    private readonly Button passwordEye;
    internal InputShell(TextBox input, bool showPasswordToggle) : this(input)
    {
        if(!showPasswordToggle) return;
        passwordEye=new PasswordEye(input);
        Controls.Add(passwordEye);
        PerformLayout();
    }
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        bool rtl=RightToLeft==RightToLeft.Yes;
        if(edit!=null) edit.SetBounds(passwordEye!=null && rtl?38:12,Math.Max(4,(Height-edit.PreferredHeight)/2),Math.Max(1,Width-(passwordEye==null?24:50)),edit.PreferredHeight);
        if(passwordEye!=null) passwordEye.SetBounds(rtl?5:Math.Max(0,Width-39),4,34,Math.Max(1,Height-8));
    }
    protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); e.Graphics.SmoothingMode=SmoothingMode.AntiAlias; Rectangle r=new Rectangle(0,0,Math.Max(1,Width-1),Math.Max(1,Height-1)); using(GraphicsPath path=Card.Shape(r,10)) using(SolidBrush b=new SolidBrush(BackColor)) using(Pen pen=new Pen(edit.Focused?Color.FromArgb(128,166,181):Color.FromArgb(64,72,86))) { e.Graphics.FillPath(b,path); e.Graphics.DrawPath(pen,path); } }
}
internal sealed class PasswordEye : Button
{
    private readonly TextBox edit;
    internal PasswordEye(TextBox edit)
    {
        this.edit=edit;
        Cursor=Cursors.Hand;
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        SetMasked(true);
        edit.TextChanged+=delegate { if(edit.TextLength==0) SetMasked(true); };
    }
    private void SetMasked(bool masked)
    {
        edit.UseSystemPasswordChar=masked;
        AccessibleName=masked ? "Show password / نمایش گذرواژه" : "Hide password / پنهان کردن گذرواژه";
        Invalidate();
    }
    protected override void OnClick(EventArgs e)
    {
        SetMasked(!edit.UseSystemPasswordChar);
        base.OnClick(e);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        float x=Width/2f,y=Height/2f;
        using(var pen=new Pen(ForeColor,1.6f))
        using(var eye=new GraphicsPath())
        {
            eye.AddBezier(x-9,y,x-4,y-7,x+4,y-7,x+9,y);
            eye.AddBezier(x+9,y,x+4,y+7,x-4,y+7,x-9,y);
            e.Graphics.DrawPath(pen,eye);
            e.Graphics.DrawEllipse(pen,x-2.5f,y-2.5f,5,5);
            if(!edit.UseSystemPasswordChar) e.Graphics.DrawLine(pen,x-8,y+7,x+8,y-7);
        }
        if(Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics,ClientRectangle);
    }
}
internal sealed class SmoothLabel : Label {
    internal SmoothLabel() { ForeColor=Color.FromArgb(232,234,240); BackColor=Color.FromArgb(29,32,40); DoubleBuffered=true; }
}
internal sealed class SmoothScroll : Panel {
    internal SmoothScroll() { DoubleBuffered=true; SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true); }
}
internal sealed class SmoothLayout : TableLayoutPanel {
    internal bool IsSurface;
    internal SmoothLayout() { DoubleBuffered=true; SetStyle(ControlStyles.AllPaintingInWmPaint|ControlStyles.ResizeRedraw,true); }
    protected override void OnPaintBackground(PaintEventArgs e) {
        if(!IsSurface) { base.OnPaintBackground(e); return; }
        e.Graphics.Clear(Parent==null?Color.FromArgb(20,22,28):Parent.BackColor);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        Rectangle r=new Rectangle(0,0,Math.Max(1,Width-1),Math.Max(1,Height-1));
        using(GraphicsPath p=Card.Shape(r,20)) using(SolidBrush b=new SolidBrush(BackColor)) using(Pen pen=new Pen(Color.FromArgb(48,54,66))) { e.Graphics.FillPath(b,p); e.Graphics.DrawPath(pen,p); }
    }
}
internal sealed class SmoothCheckBox : CheckBox {
    internal SmoothCheckBox() { SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true); ForeColor=Color.FromArgb(232,234,240); }
    protected override void OnPaint(PaintEventArgs e) {
        e.Graphics.Clear(BackColor); e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        bool rtl=RightToLeft==RightToLeft.Yes; Rectangle r=new Rectangle(rtl?Width-21:1,(Height-17)/2,17,17);
        using(GraphicsPath p=Card.Shape(r,4)) using(SolidBrush b=new SolidBrush(Checked?Color.FromArgb(57,78,89):Color.FromArgb(24,28,35))) using(Pen pen=new Pen(Color.FromArgb(91,104,116))) { e.Graphics.FillPath(b,p); e.Graphics.DrawPath(pen,p); }
        if(Checked) using(Pen pen=new Pen(ForeColor,1.8f)) e.Graphics.DrawLines(pen,new Point[]{new Point(r.X+4,r.Y+8),new Point(r.X+7,r.Y+11),new Point(r.X+13,r.Y+5)});
        Rectangle text=new Rectangle(rtl?0:27,0,Math.Max(0,Width-28),Height);
        TextRenderer.DrawText(e.Graphics,Text,Font,text,ForeColor,TextFormatFlags.VerticalCenter|(rtl?TextFormatFlags.Right|TextFormatFlags.RightToLeft:TextFormatFlags.Left));
        if(Focused) ControlPaint.DrawFocusRectangle(e.Graphics,text);
    }
}
internal sealed class ConnectionArtwork : Control {
    private readonly Timer animation=new Timer();
    private float angle;
    internal int Frames;
    internal bool MotionAllowed { get { return MotionEnabled(); } }
    private bool working;
    private bool? online;
    internal bool Farsi;
    internal bool Working { get { return working; } set { working=value; UpdateTimer(); Invalidate(); } }
    internal ConnectionArtwork() { DoubleBuffered=true; SetStyle(ControlStyles.ResizeRedraw,true); animation.Interval=33; animation.Tick+=delegate { Form f=FindForm(); if(f!=null && f.WindowState==FormWindowState.Minimized) return; Frames++; angle=(angle+2.2f)%360; Invalidate(); }; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action,uint param,out bool result,uint flags);
    private bool MotionEnabled() { bool enabled; return !SystemParametersInfo(0x1042,0,out enabled,0) || enabled; }
    private void UpdateTimer() { animation.Enabled=working && Visible && MotionEnabled(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); UpdateTimer(); }
    internal void SetReport(ConnectionReport report) { online=report.Online; Invalidate(); }
    protected override void Dispose(bool disposing) { if(disposing) animation.Dispose(); base.Dispose(disposing); }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e); Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
        float cx=Width/2f,cy=Height/2f-12; float radius=Math.Min(Math.Min(Width*.32f,Height*.30f),72);
        if(radius<20) return;
        using(Pen grid=new Pen(Color.FromArgb(46,58,68),1)) {
            g.DrawEllipse(grid,cx-radius,cy-radius,radius*2,radius*2);
            g.DrawEllipse(grid,cx-radius-12,cy-radius-12,radius*2+24,radius*2+24);
            g.DrawLine(grid,cx-radius-24,cy,cx+radius+24,cy); g.DrawLine(grid,cx,cy-radius-24,cx,cy+radius+24);
        }
        using(Pen orbit=new Pen(Color.FromArgb(117,159,173),2)) g.DrawArc(orbit,cx-radius,cy-radius,radius*2,radius*2,working?angle:220,working?100:68);
        float dot=(working?angle:288)*(float)Math.PI/180;
        float dx=cx+(float)Math.Cos(dot)*radius,dy=cy+(float)Math.Sin(dot)*radius;
        using(SolidBrush glow=new SolidBrush(Color.FromArgb(25,144,190,203))) g.FillEllipse(glow,dx-11,dy-11,22,22);
        using(SolidBrush point=new SolidBrush(Color.FromArgb(153,197,204))) g.FillEllipse(point,dx-4,dy-4,8,8);
        using(SolidBrush fill=new SolidBrush(Color.FromArgb(23,30,38))) g.FillEllipse(fill,cx-45,cy-45,90,90);
        using(Pen mark=new Pen(Color.FromArgb(232,234,240),2.6f)) { mark.StartCap=mark.EndCap=LineCap.Round; g.DrawArc(mark,cx-25,cy-22,50,46,205,130); g.DrawArc(mark,cx-15,cy-9,30,27,207,126); }
        using(SolidBrush fill=new SolidBrush(Color.FromArgb(232,234,240))) g.FillEllipse(fill,cx-3,cy+12,6,6);
        string text=working?(Farsi?"در حال بررسی":"CHECKING HTTPS"):online==true?(Farsi?"اتصال تأیید شد":"CONNECTION VERIFIED"):(Farsi?"شبکهٔ شما":"YOUR NETWORK");
        TextRenderer.DrawText(g,text,Font,new Rectangle(0,Height-25,Width,22),ForeColor,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
    }
}
internal sealed class TimingChart : Control {
    private readonly List<double?> history=new List<double?>();
    internal bool Farsi;
    internal TimingChart() { DoubleBuffered=true; SetStyle(ControlStyles.ResizeRedraw,true); }
    internal void Add(ConnectionReport report) {
        double sum=0; int count=0;
        foreach(double? value in report.TargetMs) { if(value.HasValue) { sum+=value.Value; count++; } }
        history.Add(count==0?(double?)null:sum/count); if(history.Count>24) history.RemoveAt(0); Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e); Graphics g=e.Graphics; g.SmoothingMode=SmoothingMode.AntiAlias;
        Color text=ForeColor; int leftWidth=Width; int top=30,bottom=Height-20;
        if(leftWidth<80 || bottom<=top) return;
        string title=Farsi?"زمان پاسخ HTTPS · میلی‌ثانیه":"HTTPS RESPONSE TIME · ms";
        var direction=Farsi?TextFormatFlags.Right|TextFormatFlags.RightToLeft:TextFormatFlags.Left;
        TextRenderer.DrawText(g,title,Font,new Rectangle(0,0,Width,top),text,direction);
        using(Pen grid=new Pen(Color.FromArgb(51,58,69))) for(int i=0;i<3;i++) { int y=top+(bottom-top)*i/2; g.DrawLine(grid,0,y,leftWidth-24,y); }
        double max=100; foreach(double? value in history) if(value.HasValue) max=Math.Max(max,value.Value*1.15);
        PointF? previous=null;
        using(Pen line=new Pen(Color.FromArgb(144,187,201),2)) using(SolidBrush dot=new SolidBrush(text)) {
            for(int i=0;i<history.Count;i++) {
                float x=8+i*(leftWidth-40)/23f;
                if(Farsi) x=leftWidth-24-x;
                if(!history[i].HasValue) { previous=null; using(Pen fail=new Pen(Color.FromArgb(132,143,158))) { g.DrawLine(fail,x-3,bottom-3,x+3,bottom+3); g.DrawLine(fail,x-3,bottom+3,x+3,bottom-3); } continue; }
                PointF point=new PointF(x,bottom-(float)(history[i].Value/max)*(bottom-top));
                if(previous.HasValue) g.DrawLine(line,previous.Value,point); g.FillEllipse(dot,point.X-3,point.Y-3,6,6); previous=point;
            }
        }
        if(history.Count==0) TextRenderer.DrawText(g,Farsi?"پس از بررسی اتصال، نمودار نمایش داده می‌شود.":"Run a check to start your session history.",Font,new Rectangle(8,top+12,leftWidth-40,42),text,TextFormatFlags.WordBreak|direction);
        else { double? latest=history[history.Count-1]; TextRenderer.DrawText(g,latest.HasValue?latest.Value.ToString("0")+" ms":(Farsi?"پاسخ دریافت نشد":"No response"),Font,new Rectangle(Farsi?0:leftWidth-100,0,100,top),text,direction); }
    }
}
