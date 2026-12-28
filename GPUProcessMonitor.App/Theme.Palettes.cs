using System.Drawing.Drawing2D;
namespace GPUProcessMonitor.App;

internal static partial class Theme
{
    public static readonly string[] Names=["Midnight","Cyberpunk","Matrix","Cyber Atlas"];
    public static int Style { get; private set; }
    private static Color[] Current()=>[Background,Panel,Raised,Line,Ink,Soft,Mint,Blue,Purple,Orange,Selected];
    private static Color[]? original;
    public static void Choose(int style,Form? root=null)
    {
        if(style==Style || style<0 || style>=Names.Length) return;
        var old=Current();
        original??=old;
        string hex=style switch {
            1=>"0D071B 19112D 291945 483161 F8F2FF C2B1E2 20F9E3 48CEFF FF65DB FFD267 50326F",
            2=>"020905 07170F 0B291A 16452A D9FFE6 92CEA7 51FF87 65EAB9 B4FD72 E5F378 115732",
            3=>"040F14 0B2029 11313A 214651 E2FAFF 99C2CC 29F2C4 4ACFF5 A2B9FF FFC157 16545A",
            _=>"" };
        var next=style==0 ? original : hex.Split(' ').Select(s=>Color.FromArgb(255,Color.FromArgb(Convert.ToInt32(s,16)))).ToArray();
        Style=style;
        Background=next[0]; Panel=next[1]; Raised=next[2]; Line=next[3]; Ink=next[4]; Soft=next[5];
        Mint=next[6]; Blue=next[7]; Purple=next[8]; Orange=next[9]; Selected=next[10];
        Color Map(Color c)=>Array.IndexOf(old,c) is int i && i>=0 ? next[i] : c;
        void Update(Control c)
        {
            if(c.IsDisposed) return;
            if(c is not ScrollBar)
            {
                if(Map(c.BackColor)!=c.BackColor) c.BackColor=Map(c.BackColor);
                if(Map(c.ForeColor)!=c.ForeColor) c.ForeColor=Map(c.ForeColor);
            }
            if(c is Label { Tag: TraceStyle t }) c.ForeColor=Accent(t.Index,t.Fallback);
            if(c is Button button) button.FlatAppearance.MouseOverBackColor=Line;
            if(c is DataGridView grid)
            {
                grid.GridColor=Raised;
                grid.BackgroundColor=Panel;
                void Tint(DataGridViewCellStyle cell)
                {
                    cell.BackColor=Map(cell.BackColor); cell.ForeColor=Map(cell.ForeColor);
                    cell.SelectionBackColor=Map(cell.SelectionBackColor); cell.SelectionForeColor=Map(cell.SelectionForeColor);
                }
                // The getter can return a copy, so the style has to be assigned again.
                var cells=grid.DefaultCellStyle; Tint(cells); grid.DefaultCellStyle=cells;
                var headers=grid.ColumnHeadersDefaultCellStyle; Tint(headers); grid.ColumnHeadersDefaultCellStyle=headers;
                Tint(grid.AlternatingRowsDefaultCellStyle);
                foreach(DataGridViewColumn col in grid.Columns) Tint(col.DefaultCellStyle);
            }
            foreach(Control child in c.Controls) Update(child);
            if(c is Form form) foreach(var other in form.OwnedForms) Update(other);
            c.Invalidate();
        }
        if(root!=null) Update(root);
    }

    private sealed record TraceStyle(int Index,Color Fallback);
    public static void TraceLabel(Label label,int i,Color color)
    {
        label.Tag=new TraceStyle(i,color);
        label.ForeColor=Accent(i,color);
    }

    public static Color Accent(int i,Color fallback)=>Style switch {
        1=>new[]{Blue,Purple,Mint,Orange,Color.HotPink,Color.Aqua,Color.Plum,Color.Gold}[i],
        2=>i%3==0?Mint:i%3==1?Blue:Purple,
        3=>i%4==0?Blue:i%4==1?Orange:i%4==2?Mint:Purple,
        _=>fallback };

    private sealed class PaletteCombo : ComboBox
    {
        public PaletteCombo()
        {
            DrawMode=DrawMode.OwnerDrawFixed;
            ItemHeight=LogicalToDeviceUnits(21);
            DropDownClosed+=(_,_)=>Invalidate();
        }
        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool active=(e.State & DrawItemState.Selected)!=0;
            using var brush=new SolidBrush(active?Selected:Raised);
            e.Graphics.FillRectangle(brush,e.Bounds);
            if(e.Index<0 || e.Index>=Items.Count) return;
            var bounds=e.Bounds; bounds.X+=4; bounds.Width-=5;
            TextRenderer.DrawText(e.Graphics,GetItemText(Items[e.Index]),Font,bounds,active?Mint:Ink,
                TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if(m.Msg is not (15 or 0x318 or 0x317) || !IsHandleCreated || Width<24 || Height<8) return;
            using var g=m.Msg==15 ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam);
            int w=SystemInformation.VerticalScrollBarWidth+3,x=Width-w/2-1,y=Height/2;
            using var bg=new LinearGradientBrush(ClientRectangle,Raised,Selected,90);
            g.FillRectangle(bg,Width-w,0,w,Height);
            using var border=new Pen(Focused?Mint:Line);
            g.DrawRectangle(border,0,0,Width-1,Height-1);
            // Windows draws a light inner frame while the box is disabled.
            if(!Enabled) { using var inner=new Pen(Raised); g.DrawRectangle(inner,1,1,Width-3,Height-3); g.DrawRectangle(inner,2,2,Width-5,Height-5); }
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var pen=new Pen(Mint,1.7f);
            int d=DroppedDown?-2:2;
            g.DrawLines(pen,new Point[]{new(x-4,y-d),new(x,y+d),new(x+4,y-d)});
        }
    }
}
