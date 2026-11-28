using System.Globalization;
using System.Collections.Specialized;
using System.Windows;
using System.Windows.Media;
using SuitRental.Application;

namespace SuitRental.Desktop.Controls;

/// <summary>Reusable WPF chart drawing surfaces; the drawing coordinate system stays LTR.</summary>
public abstract class AnalyticsChart : FrameworkElement
{
    INotifyCollectionChanged? observed;
    NotifyCollectionChangedEventHandler? changed;
    protected AnalyticsChart() { FlowDirection = FlowDirection.LeftToRight; SnapsToDevicePixels = true; }
    protected static Brush B(string c) => new SolidColorBrush((Color)ColorConverter.ConvertFromString(c));
    protected FormattedText T(string value, Brush brush, double size, double width, bool bold = false) =>
        new(value, CultureInfo.GetCultureInfo("ar-EG"), FlowDirection.RightToLeft,
            new Typeface(new FontFamily("pack://application:,,,/Assets/Fonts/#Cairo, Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal),
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip) { MaxTextWidth = Math.Max(1, width), Trimming = TextTrimming.CharacterEllipsis };
    protected void Text(DrawingContext dc, string value, Brush brush, double size, double x, double y, double width, bool bold = false) =>
        dc.DrawText(T(value, brush, size, width, bold), new Point(x, y));
    protected static double Nice(double n) { if (!(n > 0) || !double.IsFinite(n)) return 1; double p=Math.Pow(10,Math.Floor(Math.Log10(n))),f=n/p; return (f<=1?1:f<=2?2:f<=5?5:10)*p; }
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(nameof(Items), typeof(System.Collections.IEnumerable), typeof(AnalyticsChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, (d,e)=>((AnalyticsChart)d).Observe(e.NewValue as INotifyCollectionChanged)));
    public System.Collections.IEnumerable? Items { get=>(System.Collections.IEnumerable?)GetValue(ItemsProperty);set=>SetValue(ItemsProperty,value); }
    void Observe(INotifyCollectionChanged? source){if(observed is not null&&changed is not null)observed.CollectionChanged-=changed;observed=source;if(source is not null){changed=(_,_)=>InvalidateVisual();source.CollectionChanged+=changed;}else changed=null;}
}

public sealed class LineChart : AnalyticsChart
{
    int hover=-1;
    public LineChart(){Height=220;ClipToBounds=true;MouseMove+=Move;MouseLeave+=(_,_)=>{hover=-1;ToolTip=null;InvalidateVisual();};}
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);var rows=Items?.Cast<object>().OfType<AnalyticsPoint>().ToList()??new();if(rows.Count==0||ActualWidth<100)return;
        double l=12,r=ActualWidth-82,t=12,b=ActualHeight-30,w=r-l,h=b-t,min=Math.Min(0,(double)rows.Min(x=>x.Value)),max=Math.Max(0,(double)rows.Max(x=>x.Value));if(max==min)max=min+1;
        double step=Nice((max-min)/4);double lo=Math.Floor(min/step)*step,hi=Math.Ceiling(max/step)*step;if(hi==lo)hi=lo+step;
        for(double v=lo;v<=hi+step*.01;v+=step){double y=t+(hi-v)/(hi-lo)*h;dc.DrawLine(new Pen(v==0?B("#668FAFC0"):B("#14FFFFFF"),v==0?1.3:1),new Point(l,y),new Point(r,y));string label=v>=1e6?$"{v/1e6:0.#} مليون":v>=1000?$"{v/1000:0.#} ألف":v.ToString("0");Text(dc,label,B("#AFC0D0"),11,r+5,y-8,74);}
        var pts=rows.Select((x,i)=>new Point(rows.Count==1?(l+r)/2:r-i*w/Math.Max(1,rows.Count-1),t+(hi-(double)x.Value)/(hi-lo)*h)).ToList();
        if(pts.Count>1){var area=new StreamGeometry();using(var c=area.Open()){c.BeginFigure(new Point(pts[0].X,b),true,true);c.LineTo(pts[0],true,false);foreach(var p in pts.Skip(1))c.LineTo(p,true,false);c.LineTo(new Point(pts[^1].X,b),true,false);}dc.DrawGeometry(new LinearGradientBrush(Color.FromArgb(75,244,200,74),Color.FromArgb(0,244,200,74),90),null,area);
            var line=Smooth(pts);dc.DrawGeometry(null,new Pen(B("#F4C84A"),3){LineJoin=PenLineJoin.Round},line);}
        int n=Math.Min(8,rows.Count);double gap=w/Math.Max(1,n-1);while(n>1){int sample=(int)Math.Round((rows.Count-1d)/(n-1));double maxText=rows.Where((_,i)=>i%sample==0).Select(x=>T(x.Date.ToString("d MMMM",CultureInfo.GetCultureInfo("ar-EG")),B("#AFC0D0"),10,300).WidthIncludingTrailingWhitespace).DefaultIfEmpty(0).Max();if(gap>=maxText+8)break;n--;}
        var indexes=Enumerable.Range(0,n).Select(i=>n==1?rows.Count-1:(int)Math.Round(i*(rows.Count-1d)/(n-1))).Distinct();foreach(int i in indexes){var p=pts[i];if(rows.Count<=31||i==hover)dc.DrawEllipse(B("#FFFFFF"),new Pen(B("#F4C84A"),2),p,i==hover?6:4,i==hover?6:4);Text(dc,rows[i].Date.ToString("d MMMM",CultureInfo.GetCultureInfo("ar-EG")),B("#AFC0D0"),10,p.X-54,b+3,108);}
        if(hover>=0&&hover<pts.Count){var p=pts[hover];dc.DrawLine(new Pen(B("#59FFFFFF"),1){DashStyle=DashStyles.Dash},new Point(p.X,t),new Point(p.X,b));dc.DrawEllipse(B("#FFFFFF"),new Pen(B("#F4C84A"),2),p,6,6);}
    }
    static StreamGeometry Smooth(IReadOnlyList<Point> p)
    {
        var g=new StreamGeometry();if(p.Count==0)return g;
        if(p.Count==1){using var only=g.Open();only.BeginFigure(p[0],false,false);return g;}
        int n=p.Count-1;var h=new double[n];var d=new double[n];var m=new double[n+1];
        for(int i=0;i<n;i++){h[i]=Math.Abs(p[i+1].X-p[i].X);d[i]=(p[i+1].Y-p[i].Y)/(p[i+1].X-p[i].X);}
        m[0]=d[0];m[n]=d[n-1];
        for(int i=1;i<n;i++)
        {
            if(d[i-1]*d[i]<=0){m[i]=0;continue;}
            double w1=2*h[i]+h[i-1],w2=h[i]+2*h[i-1];
            m[i]=(w1+w2)/(w1/d[i-1]+w2/d[i]);
        }
        for(int i=0;i<n;i++)
        {
            if(d[i]==0){m[i]=0;m[i+1]=0;continue;}
            double a=m[i]/d[i],b=m[i+1]/d[i],s=a*a+b*b;
            if(s>9){double tau=3/Math.Sqrt(s);m[i]=tau*a*d[i];m[i+1]=tau*b*d[i];}
        }
        using(var c=g.Open())
        {
            c.BeginFigure(p[0],false,false);
            for(int i=0;i<n;i++)
            {
                double dx=p[i+1].X-p[i].X;
                c.BezierTo(new Point(p[i].X+dx/3,p[i].Y+m[i]*dx/3),
                    new Point(p[i+1].X-dx/3,p[i+1].Y-m[i+1]*dx/3),p[i+1],true,false);
            }
        }
        g.Freeze();return g;
    }
    void Move(object? s,System.Windows.Input.MouseEventArgs e){var rows=Items?.Cast<object>().OfType<AnalyticsPoint>().ToList();if(rows is null||rows.Count==0)return;double x=e.GetPosition(this).X,l=12,r=ActualWidth-82;hover=rows.Count==1?0:(int)Math.Clamp(Math.Round((r-x)/(r-l)*(rows.Count-1)),0,rows.Count-1);ToolTip=$"{rows[hover].Date:dd/MM/yyyy} · {Ar.Money(rows[hover].Value)}";InvalidateVisual();}
}

public sealed class DonutChart : AnalyticsChart
{
    int hover=-1;
    public DonutChart(){Height=245;MouseMove+=Move;MouseLeave+=(_,_)=>{ToolTip=null;hover=-1;InvalidateVisual();};}
    protected override void OnRender(DrawingContext dc){base.OnRender(dc);var rows=Items?.Cast<object>().OfType<AnalyticsStatus>().Where(x=>x.Count>0).ToList()??new();double x=ActualWidth/2,y=108,r=Math.Min(100,ActualWidth/2-8),inner=r*.68;if(rows.Count==0||r<5)return;double total=rows.Sum(z=>z.Count),a=-90;for(int j=0;j<rows.Count;j++){var z=rows[j];double sweep=360*z.Count/total;double off=j==hover?4:0,mid=(a+sweep/2)*Math.PI/180,xx=x+off*Math.Cos(mid),yy=y+off*Math.Sin(mid);var g=Slice(xx,yy,r+off,inner+off,a,sweep);dc.DrawGeometry(B(z.Color),new Pen(B("#FFFFFF"),2),g);a+=sweep;}Text(dc,total.ToString("0"),B("#203B53"),30,x-40,y-22,80,true);Text(dc,"بدلة",B("#667085"),12,x-32,y+14,64);}
    void Move(object? sender,System.Windows.Input.MouseEventArgs e){var rows=Items?.Cast<object>().OfType<AnalyticsStatus>().Where(x=>x.Count>0).ToList();if(rows is null||rows.Count==0)return;var p=e.GetPosition(this);double cx=ActualWidth/2,cy=108,dx=p.X-cx,dy=p.Y-cy,r=Math.Sqrt(dx*dx+dy*dy),outer=Math.Min(100,ActualWidth/2-8),inner=outer*.68;if(r<inner||r>outer){hover=-1;ToolTip=null;}else{double angle=(Math.Atan2(dy,dx)*180/Math.PI+90+360)%360;double start=0,total=rows.Sum(x=>x.Count);hover=rows.FindIndex(z=>{double end=start+360*z.Count/total;bool hit=angle>=start&&angle<end;start=end;return hit;});if(hover>=0)ToolTip=$"{rows[hover].Name} · {rows[hover].Count} ({rows[hover].Percent:0.#}%)";}InvalidateVisual();}
    static StreamGeometry Slice(double x,double y,double r,double i,double a,double sw){var g=new StreamGeometry{FillRule=FillRule.EvenOdd};using var c=g.Open();Point P(double q,double d)=>new(x+q*Math.Cos(d*Math.PI/180),y+q*Math.Sin(d*Math.PI/180));if(sw>359.9){var p=P(r,-90);c.BeginFigure(p,true,true);c.ArcTo(P(r,90),new Size(r,r),0,false,SweepDirection.Clockwise,true,false);c.ArcTo(p,new Size(r,r),0,false,SweepDirection.Clockwise,true,false);p=P(i,-90);c.BeginFigure(p,true,true);c.ArcTo(P(i,90),new Size(i,i),0,false,SweepDirection.Counterclockwise,true,false);c.ArcTo(p,new Size(i,i),0,false,SweepDirection.Counterclockwise,true,false);}else{c.BeginFigure(P(r,a),true,true);c.LineTo(P(i,a),true,false);c.ArcTo(P(i,a+sw),new Size(i,i),0,sw>180,SweepDirection.Clockwise,true,false);c.LineTo(P(r,a+sw),true,false);c.ArcTo(P(r,a),new Size(r,r),0,sw>180,SweepDirection.Counterclockwise,true,false);}g.Freeze();return g;}
}

public sealed class HorizontalBarChart : AnalyticsChart
{
    int hover=-1;
    public HorizontalBarChart(){Height=280;MouseMove+=Move;MouseLeave+=(_,_)=>{hover=-1;ToolTip=null;InvalidateVisual();};}
    protected override void OnRender(DrawingContext dc){base.OnRender(dc);var rows=Items?.Cast<object>().OfType<AnalyticsSuit>().ToList()??new();if(rows.Count==0)return;double name=ActualWidth*.34,l=name+8,r=ActualWidth-36,rw=Math.Max(1,r-l),axis=ActualHeight-18,rh=Math.Min(42,(axis-12d)/rows.Count);int max=Math.Max(1,rows.Max(x=>x.Count)),tick=(int)Math.Ceiling(max/4d);for(int k=0;k<=4;k++){int v=Math.Min(max,k*tick);double x=r-rw*v/max;dc.DrawLine(new Pen(B("#E5E9ED"),1),new Point(x,0),new Point(x,axis-3));Text(dc,v.ToString(),B("#667085"),9,x-12,axis-12,28);}foreach(var (z,i) in rows.Select((v,i)=>(v,i))){double y=4+i*rh;Text(dc,z.Name,B("#203B53"),13,0,y,name-4,true);Text(dc,$"{z.Code} · {z.Size}",B("#667085"),10,0,y+17,name-4);double width=rw*z.Count/max;var rect=new Rect(r-width,y+3,width,18);dc.DrawRoundedRectangle(B(i==0?"#F4C84A":i==hover?"#172B3D":"#203B53"),null,rect,4,4);Text(dc,z.Count.ToString(),B("#203B53"),12,r+2,y+2,30,true);}}
    void Move(object? s,System.Windows.Input.MouseEventArgs e){var rows=Items?.Cast<object>().OfType<AnalyticsSuit>().ToList();if(rows is null||rows.Count==0)return;double rh=Math.Min(42,(ActualHeight-30d)/rows.Count);hover=Math.Clamp((int)(e.GetPosition(this).Y/rh),0,rows.Count-1);ToolTip=$"{rows[hover].Name} · {rows[hover].Code} · {rows[hover].Size} · {rows[hover].Count} حجز";InvalidateVisual();}
}

public sealed class ColumnChart : AnalyticsChart
{
    int hover=-1;
    public ColumnChart(){Height=250;MouseMove+=Move;MouseLeave+=(_,_)=>{hover=-1;ToolTip=null;InvalidateVisual();};}
    protected override void OnRender(DrawingContext dc){base.OnRender(dc);var rows=Items?.Cast<object>().OfType<AnalyticsCategory>().ToList()??new();if(rows.Count==0)return;double l=12,r=ActualWidth-64,t=12,b=ActualHeight-52,w=r-l,h=b-t,max=Math.Max(1,(double)rows.Max(x=>x.Value)),step=Nice(max/4);double sum=(double)rows.Sum(x=>x.Value);for(double v=0;v<=max+step*.01;v+=step){double y=b-v/max*h;dc.DrawLine(new Pen(B("#E5E9ED"),1),new Point(l,y),new Point(r,y));Text(dc,v>=1000?$"{v/1000:0.#} ألف":v.ToString("0"),B("#667085"),10,r+4,y-7,58);}double slot=w/rows.Count,bw=Math.Min(64,slot*.62);for(int i=0;i<rows.Count;i++){var z=rows[i];double x=r-(i+.5)*slot-bw/2,bh=(double)z.Value/max*h,y=b-bh;dc.DrawRoundedRectangle(B(i==hover?"#D9AD2F":"#F4C84A"),null,new Rect(x,y,bw,Math.Max(1,bh)),6,6);Text(dc,z.AmountLabel,B("#203B53"),10,x-12,y-19,bw+24,true);Text(dc,z.Name,B("#203B53"),10,x-slot*.2,b+7,slot*1.4);}}
    void Move(object? s,System.Windows.Input.MouseEventArgs e){var rows=Items?.Cast<object>().OfType<AnalyticsCategory>().ToList();if(rows is null||rows.Count==0)return;double l=12,r=ActualWidth-64,slot=(r-l)/rows.Count;hover=Math.Clamp((int)((r-e.GetPosition(this).X)/slot),0,rows.Count-1);double total=(double)rows.Sum(x=>x.Value),share=total==0?0:(double)rows[hover].Value/total*100;ToolTip=$"{rows[hover].Name} · {rows[hover].AmountLabel} · {share:0.#}%";InvalidateVisual();}
}
