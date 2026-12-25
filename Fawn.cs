using System.Drawing.Drawing2D;

// Coordinates follow the leaping fawn artwork. Articulated parts rotate about their roots.
static class Fawn
{
    public static void Draw(Graphics g, float x, float y, float size, float jump = 0, bool blink = false)
    {
        var saved = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(x+size*(.5f+.035f*jump), y+size*(.5f-.105f*jump));
        g.ScaleTransform(size/600,size/600);
        g.RotateTransform(-6*jump);
        g.TranslateTransform(-340,-905);
        using var coat = new SolidBrush(Style.Hex("ED713A"));
        using var cream = new SolidBrush(Style.Hex(Style.Light && size > 50 ? "FFFAEC" : "FFE8C9"));
        using var cocoa = new SolidBrush(Style.Hex("793116"));
        using var rust = new SolidBrush(Style.Hex("A43D16"));
        void Shape(Brush b, params int[] v)
        {
            using var p = new GraphicsPath();
            for(int i=0; i+7<v.Length; i+=6) p.AddBezier(v[i],v[i+1],v[i+2],v[i+3],v[i+4],v[i+5],v[i+6],v[i+7]);
            p.CloseFigure(); g.FillPath(b,p);
        }
        GraphicsState Pivot(int a,int b,float angle)
        {
            var s=g.Save(); g.TranslateTransform(a,b); g.RotateTransform(angle); g.TranslateTransform(-a,-b); return s;
        }
        var legs=Pivot(398,1070,-15*jump);
        Shape(coat,350,1050,470,1010,542,1070,529,1105,509,1139,479,1052,385,1094);
        Shape(cocoa,490,1101,506,1095,513,1084,520,1071,550,1112,520,1127,490,1101);
        Shape(coat,333,1101,434,1134,447,1198,471,1156,488,1127,420,1076,395,1075);
        Shape(cocoa,431,1153,448,1147,458,1139,466,1129,490,1160,462,1188,431,1153);
        g.Restore(legs);
        var tail=Pivot(213,1015,15*jump);
        Shape(cream,216,1043,166,1059,106,1019,135,1010,105,970,153,918,168,936,190,973,242,939,216,1043);
        Shape(coat,208,1012,205,980,194,982,184,954,224,961,235,986,230,1006);
        g.Restore(tail);
        var back=Pivot(225,1075,13*jump);
        Shape(coat,246,1056,166,1051,94,1083,102,1118,113,1155,176,1090,235,1109);
        Shape(cocoa,120,1089,126,1107,130,1114,142,1124,99,1148,89,1115,120,1089);
        Shape(coat,208,1080,179,1126,103,1168,136,1190,157,1205,246,1137,273,1096);
        Shape(cocoa,146,1151,153,1167,160,1174,169,1182,133,1209,111,1181,146,1151);
        g.Restore(back);
        Shape(coat,179,1078,170,1002,240,966,313,990,364,1009,327,941,400,939,472,940,388,1134,236,1120);
        Shape(cream,243,1116,278,1052,367,1106,402,979,426,940,491,927,460,977,418,1024,508,1144,243,1116);
        g.FillEllipse(cream,246,997,36,21);g.FillEllipse(cream,219,1028,33,24);g.FillEllipse(cream,278,1022,32,21);
        using var twig = new Pen(rust,38){StartCap=LineCap.Round,EndCap=LineCap.Round};
        g.DrawBezier(twig,378,755,369,683,328,684,292,658);
        g.DrawBezier(twig,369,709,342,681,343,657,354,638);
        g.DrawLine(twig,377,724,397,683);
        var ear=Pivot(314,837,-10*jump);
        Shape(coat,333,880,225,914,132,816,157,704,162,657,362,678,353,816);
        Shape(cream,318,853,239,861,201,807,200,730,278,728,322,777,318,853);
        g.Restore(ear);
        Shape(coat,263,890,247,720,449,684,521,829,537,860,569,838,578,872,564,965,458,987,383,997,326,999,266,959,263,890);
        Shape(cream,409,999,280,945,364,751,495,836,535,865,560,842,578,873,566,952,479,967,442,1005);
        Shape(cocoa,545,853,571,838,589,866,574,882,553,885,532,863,545,853);
        foreach(var pt in new Point[]{new(387,782),new(427,761),new(462,793)})
        {
            var spot=Pivot(pt.X,pt.Y,pt.X==462?35:13);
            int w=pt.X==462?17:21;
            g.FillEllipse(cream,pt.X-w,pt.Y-12,w*2,24);g.Restore(spot);
        }
        if(blink)
        {
            using var lid=new Pen(cocoa,12){StartCap=LineCap.Round,EndCap=LineCap.Round};
            g.DrawBezier(lid,420,891,426,860,465,860,480,891);
        }
        else
        {
            g.FillEllipse(cocoa,421,846,66,73);g.FillEllipse(cream,449,854,21,21);
        }
        g.Restore(saved);
    }
}
