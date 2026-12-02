using System;
using System.Collections.Generic;
using System.Drawing;
using Size = System.Drawing.Size;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace FrameStudio
{
    internal sealed class Photo
    {
        public string Path, FaceStatus = "Checking for faces…";
        public RectangleF[] Faces = new RectangleF[0];
        public double PanX, PanY, Zoom = 1, Roll, Tilt;
        public double SuggestedRoll, SuggestedTilt;
        public bool HasGeometry;
        public int Fit;
        public double[] CropRoom;
        public double SourceAspect;
        public Size SourceSize;
        public bool GroupSides=true;
        public override string ToString() { return System.IO.Path.GetFileName(Path); }
    }

    internal sealed class Logo
    {
        public string Name;
        public Bitmap Image;
        public int Position, Plate = 1;
        public double X = .5, Y = .5, Size = .17;
        public override string ToString() { return Name; }
    }

    internal sealed class Frame : IDisposable
    {
        public Bitmap Image;
        public Bitmap Cutout;
        public Frame Upright;
        public Frame Group;
        public RectangleF Slot;
        public RectangleF? ProtectedSlot;
        public bool Ready;
        public string Note;
        public void Dispose()
        {
            if (Image != null) Image.Dispose();
            if (Cutout != null) Cutout.Dispose();
            if (Upright != null) Upright.Dispose();
            if (Group != null) Group.Dispose();
        }
    }

    internal static class Engine
    {
        public static Bitmap Load(string path, int limit)
        {
            Size original;
            return LoadSized(path,limit,out original);
        }
        public static Bitmap LoadSized(string path, int limit,out Size original)
        {
            using (var stream = File.OpenRead(path))
            using (var source = Image.FromStream(stream, true, true))
            {
                if (source.PropertyIdList.Contains(274))
                {
                    var data = source.GetPropertyItem(274).Value;
                    var rotations = new[] { RotateFlipType.RotateNoneFlipNone, RotateFlipType.RotateNoneFlipNone,
                        RotateFlipType.RotateNoneFlipX, RotateFlipType.Rotate180FlipNone, RotateFlipType.Rotate180FlipX,
                        RotateFlipType.Rotate90FlipX, RotateFlipType.Rotate90FlipNone, RotateFlipType.Rotate270FlipX, RotateFlipType.Rotate270FlipNone };
                    if (data.Length > 0 && data[0] < rotations.Length) source.RotateFlip(rotations[data[0]]);
                }
                original=source.Size;
                return Resize(source, limit);
            }
        }

        public static Bitmap Resize(Image source, int limit)
        {
            double scale = limit <= 0 ? 1 : Math.Min(1, limit / (double)Math.Max(source.Width, source.Height));
            return ResizeTo(source,Math.Max(1,(int)Math.Round(source.Width*scale)),Math.Max(1,(int)Math.Round(source.Height*scale)));
        }
        static Bitmap ResizeTo(Image source,int width,int height,bool sharp=false)
        {
            var target = new Bitmap(width,height,PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(target))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = sharp?InterpolationMode.NearestNeighbor:InterpolationMode.HighQualityBicubic;
                if(sharp)g.PixelOffsetMode=PixelOffsetMode.Half;
                Draw(g, source, new RectangleF(0,0,target.Width,target.Height));
            }
            return target;
        }

        static void Draw(Graphics g, Image img, RectangleF dest)
        {
            using (var attr = new ImageAttributes())
            {
                attr.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(img, Rectangle.Round(dest), 0,0,img.Width,img.Height,GraphicsUnit.Pixel,attr);
            }
        }

        static byte[] Bytes(Bitmap b)
        {
            var bits = b.LockBits(new Rectangle(0,0,b.Width,b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { var raw = new byte[b.Width*b.Height*4]; Marshal.Copy(bits.Scan0,raw,0,raw.Length); return raw; }
            finally { b.UnlockBits(bits); }
        }

        // Long near-vertical edges in different parts of the photo provide a
        // vanishing-point cue. Leave the geometry alone when the evidence disagrees.
        public static void EstimateGeometry(Bitmap image,Photo photo)
        {
            using(var map=Resize(image,640))
            {
                int w=map.Width,h=map.Height;if(w<50 || h<50)return;
                var pixels=Bytes(map);var gray=new int[w*h];
                for(int i=0;i<gray.Length;i++)gray[i]=(77*pixels[i*4+2]+150*pixels[i*4+1]+29*pixels[i*4])>>8;
                const int angles=45;const double step=.02;
                int bins=w+h+4;var votes=new int[angles,bins];var rows=new int[angles,bins];
                for(int y=2;y<h-2;y++)for(int x=2;x<w-2;x++)
                {
                    int i=x+y*w;
                    int gx=gray[i-w+1]+2*gray[i+1]+gray[i+w+1]-gray[i-w-1]-2*gray[i-1]-gray[i+w-1];
                    int gy=gray[i+w-1]+2*gray[i+w]+gray[i+w+1]-gray[i-w-1]-2*gray[i-w]-gray[i-w+1];
                    if(Math.Abs(gx)<115 || Math.Abs(gy)>.55*Math.Abs(gx))continue;
                    int center=(int)Math.Round(-gy/(double)gx/step)+angles/2;
                    // Pixel stair-steps make the local gradient noisy on shallow slopes.
                    for(int a=Math.Max(0,center-9);a<=Math.Min(angles-1,center+9);a++)
                    {
                        double m=(a-angles/2)*step;
                        int intercept=(int)Math.Round(x-m*(y-h*.5))+h/2;
                        votes[a,intercept]++;rows[a,intercept]|=1<<(y*12/h);
                    }
                }
                var lines=new List<Tuple<int,double,double>>();
                for(int a=0;a<angles;a++)for(int b=h/2;b<h/2+w;b++)
                {
                    int score=votes[a,b];if(score<h*.20)continue;
                    int bits=rows[a,b],coverage=0;while(bits!=0){bits&=bits-1;coverage++;}
                    if(coverage>=6)lines.Add(Tuple.Create(score,(b-h/2)/(double)w-.5,(a-angles/2)*step));
                }
                var unique=new List<Tuple<int,double,double>>();
                foreach(var line in lines.OrderByDescending(t=>t.Item1))
                    if(unique.All(t=>Math.Abs(t.Item2-line.Item2)>.085))unique.Add(line);
                if(unique.Count<3 || unique.Max(t=>t.Item2)-unique.Min(t=>t.Item2)<.42)return;
                var gradients=new List<double>();
                for(int i=0;i<unique.Count;i++)for(int j=0;j<i;j++)
                {
                    double dx=unique[i].Item2-unique[j].Item2;
                    if(Math.Abs(dx)>.18)gradients.Add((unique[i].Item3-unique[j].Item3)/dx);
                }
                if(gradients.Count==0)return;
                double slope=Median(gradients),centerSlope=Median(unique.Select(t=>t.Item3-slope*t.Item2));
                if(unique.Count(t=>Math.Abs(t.Item3-centerSlope-slope*t.Item2)<.035)<Math.Max(3,unique.Count*.8))return;
                double roll=Math.Atan(centerSlope)*180/Math.PI,tilt=-slope*h/(2*w*.0035);
                if(Math.Abs(roll)>16 || Math.Abs(tilt)>75 || (Math.Abs(roll)<1 && Math.Abs(tilt)<5))return;
                photo.SuggestedRoll=roll;photo.SuggestedTilt=tilt;photo.HasGeometry=true;
            }
        }
        static double Median(IEnumerable<double> values)
        {var sorted=values.OrderBy(v=>v).ToArray();return (sorted[(sorted.Length-1)/2]+sorted[sorted.Length/2])*.5;}

        // Pico's classifier and scan use the same bundled model as the web edition.
        sealed class FaceCascade
        {
            readonly int leaves, trees;
            readonly sbyte[] tests;
            readonly float[] predictions, thresholds;
            internal FaceCascade()
            {
                using(var resource=Assembly.GetExecutingAssembly().GetManifestResourceStream("FrameStudio.html"))
                using(var reader=new StreamReader(resource))
                {
                    var model=Regex.Match(reader.ReadToEnd(),@"const faceModel = '([A-Za-z0-9+/=]+)';");
                    using(var bits=new BinaryReader(new MemoryStream(Convert.FromBase64String(model.Groups[1].Value))))
                    {
                        bits.BaseStream.Position=8;
                        leaves=1<<bits.ReadInt32();
                        trees=bits.ReadInt32();
                        tests=new sbyte[trees*leaves*4];predictions=new float[trees*leaves];thresholds=new float[trees];
                        for(int tree=0;tree<trees;tree++)
                        {
                            for(int i=4;i<leaves*4;i++)tests[tree*leaves*4+i]=bits.ReadSByte();
                            for(int i=0;i<leaves;i++)predictions[tree*leaves+i]=bits.ReadSingle();
                            thresholds[tree]=bits.ReadSingle();
                        }
                    }
                }
            }
            internal double Score(byte[] gray,int width,int y,int x,double size)
            {
                double score=0;
                for(int tree=0;tree<trees;tree++)
                {
                    int root=tree*leaves*4,node=1;
                    while(node<leaves)
                    {
                        int i=root+node*4;
                        int a=((int)(y*256+tests[i]*size)>>8)*width+((int)(x*256+tests[i+1]*size)>>8);
                        int b=((int)(y*256+tests[i+2]*size)>>8)*width+((int)(x*256+tests[i+3]*size)>>8);
                        if((uint)a>=gray.Length || (uint)b>=gray.Length)return -1;
                        node=2*node+(gray[a]<=gray[b]?1:0);
                    }
                    score+=predictions[tree*leaves+node-leaves];
                    if(score<=thresholds[tree])return -1;
                }
                return score-thresholds[trees-1];
            }
        }
        static readonly Lazy<FaceCascade> FacesModel=new Lazy<FaceCascade>();
        public static RectangleF[] FindFaces(Bitmap image)
        {
            using(var small=Resize(image,1800))
            {
                int w=small.Width,h=small.Height;
                var raw=Bytes(small);
                var gray=new byte[w*h];
                for(int i=0;i<gray.Length;i++)gray[i]=(byte)((77*raw[4*i+2]+150*raw[4*i+1]+29*raw[4*i])>>8);
                var model=FacesModel.Value;
                var hits=new List<KeyValuePair<RectangleF,double>>();
                for(double size=24;size<=Math.Min(w,h);size*=1.12)
                {
                    int step=Math.Max(1,(int)(.075*size)),offset=(int)(size/2+1);
                    for(int y=offset;y<=h-offset;y+=step)for(int x=offset;x<=w-offset;x+=step)
                    {
                        double score=model.Score(gray,w,y,x,size);
                        if(score>0)hits.Add(new KeyValuePair<RectangleF,double>(
                            new RectangleF((float)(x-size/2),(float)(y-size/2),(float)size,(float)size),score));
                    }
                }
                var sorted=hits.OrderByDescending(hit=>hit.Value).ToArray();
                var used=new bool[sorted.Length];
                var result=new List<RectangleF>();
                for(int i=0;i<sorted.Length;i++)
                {
                    if(used[i])continue;
                    var reference=sorted[i].Key;
                    double score=0,left=0,top=0,size=0;
                    int count=0;
                    for(int j=i;j<sorted.Length;j++)
                    {
                        var r=sorted[j].Key;
                        var overlap=RectangleF.Intersect(reference,r);
                        double area=overlap.Width*overlap.Height;
                        if(area/(reference.Width*reference.Height+r.Width*r.Height-area)<=.2)continue;
                        used[j]=true;count++;score+=sorted[j].Value;
                        left+=r.X;top+=r.Y;size+=r.Width;
                    }
                    if(score>20)result.Add(new RectangleF((float)(left/count/w),(float)(top/count/h),(float)(size/count/w),(float)(size/count/h)));
                }
                return result.ToArray();
            }
        }

        public static double[] EstimateCropRoom(Bitmap image)
        {
            using(var small=Resize(image,640))
            {
                int w=small.Width,h=small.Height;
                if(w<40 || h<40)return new double[4];
                var raw=Bytes(small);var gray=new byte[w*h];
                for(int i=0;i<gray.Length;i++)gray[i]=(byte)((77*raw[4*i+2]+150*raw[4*i+1]+29*raw[4*i])>>8);
                var cols=new int[w];var rows=new int[h];
                for(int y=1;y<h-1;y++)for(int x=1;x<w-1;x++)
                {
                    int i=y*w+x;
                    if(Math.Abs(gray[i]-gray[i+1])+Math.Abs(gray[i]-gray[i+w])>=24){cols[x]++;rows[y]++;}
                }
                return new[]{QuietRoom(cols,h,false),QuietRoom(rows,w,false),QuietRoom(cols,h,true),QuietRoom(rows,w,true)};
            }
        }
        static double QuietRoom(int[] lines,int cross,bool reverse)
        {
            int edge=1,limit=(int)(lines.Length*.08);
            for(;edge<limit;edge++)if(lines[reverse?lines.Length-1-edge:edge]>cross*.025)break;
            return edge/(double)lines.Length;
        }

        // Locate the best connected transparent opening, preferring enclosed interior openings,
        // and build a full-resolution exterior transparency cutout mask when needed.
        static RectangleF Opening(Bitmap image, out bool enclosed, out Bitmap cutout)
        {
            enclosed = false;
            cutout = null;
            using (var map = Resize(image, 420))
            {
                var orig = Bytes(map);
                var data = (byte[])orig.Clone();
                int w = map.Width, h = map.Height;
                var queue = new int[w * h];
                long bestScore = 0;
                int bestStart = -1;
                RectangleF slot = RectangleF.Empty;
                for (int first = 0; first < w * h; first++)
                {
                    if (data[4 * first + 3] >= 110) continue;
                    int count = 1, central = 0, x0 = w, x1 = 0, y0 = h, y1 = 0;
                    queue[0] = first;
                    data[4 * first + 3] = 255;
                    for (int i = 0; i < count; i++)
                    {
                        int p = queue[i], x = p % w, y = p / w;
                        x0 = Math.Min(x, x0); x1 = Math.Max(x, x1); y0 = Math.Min(y, y0); y1 = Math.Max(y, y1);
                        if (x > w * .1 && x < w * .9 && y > h * .1 && y < h * .9) central++;
                        if (x > 0) TakeClear(p - 1, data, queue, ref count);
                        if (x + 1 < w) TakeClear(p + 1, data, queue, ref count);
                        if (y > 0) TakeClear(p - w, data, queue, ref count);
                        if (y + 1 < h) TakeClear(p + w, data, queue, ref count);
                    }
                    bool isEnclosed = x0 > 0 && y0 > 0 && x1 < w - 1 && y1 < h - 1;
                    long score = count + central * 3L + (isEnclosed && count > w * h * .08 ? 4L * w * h : 0L);
                    if (count >= Math.Max(1, w * h / 100) && score > bestScore)
                    {
                        bestScore = score;
                        bestStart = first;
                        enclosed = isEnclosed;
                        slot = new RectangleF(x0 / (float)w, y0 / (float)h, (x1 - x0 + 1) / (float)w, (y1 - y0 + 1) / (float)h);
                    }
                }
                if (!slot.IsEmpty && bestStart >= 0)
                {
                    Buffer.BlockCopy(orig, 0, data, 0, orig.Length);
                    int count = 1; queue[0] = bestStart; data[bestStart * 4 + 3] = 255;
                    for (int i = 0; i < count; i++)
                    {
                        int p = queue[i], x = p % w, y = p / w;
                        if (x > 0) TakeClear(p - 1, data, queue, ref count);
                        if (x + 1 < w) TakeClear(p + 1, data, queue, ref count);
                        if (y > 0) TakeClear(p - w, data, queue, ref count);
                        if (y + 1 < h) TakeClear(p + w, data, queue, ref count);
                    }
                    bool hasExterior = false;
                    for (int i = 0; i < w * h; i++)
                    {
                        if (data[i * 4 + 3] < 110) { hasExterior = true; break; }
                    }
                    if (hasExterior)
                        cutout = BuildCutout(image, (bestStart % w + .5) / w, (bestStart / w + .5) / h, slot);
                }
                return slot;
            }
        }
        static Bitmap BuildCutout(Bitmap image, double seedX, double seedY, RectangleF slot)
        {
            int w = image.Width, h = image.Height;
            var data = Bytes(image);
            int sx = Math.Min(w - 1, Math.Max(0, (int)Math.Floor(seedX * w)));
            int sy = Math.Min(h - 1, Math.Max(0, (int)Math.Floor(seedY * h)));
            int start = sy * w + sx;
            if (data[start * 4 + 3] >= 110)
            {
                start = -1;
                int x0 = Math.Max(0, (int)Math.Floor(slot.X * w)), x1 = Math.Min(w - 1, (int)Math.Ceiling(slot.Right * w));
                int y0 = Math.Max(0, (int)Math.Floor(slot.Y * h)), y1 = Math.Min(h - 1, (int)Math.Ceiling(slot.Bottom * h));
                int cx = (x0 + x1) / 2, cy = (y0 + y1) / 2;
                int maxR = Math.Max(x1 - x0, y1 - y0);
                for (int r = 0; r <= maxR && start < 0; r++)
                {
                    for (int dy = -r; dy <= r && start < 0; dy++)
                    {
                        int py = cy + dy;
                        if (py < y0 || py > y1) continue;
                        for (int dx = -r; dx <= r; dx++)
                        {
                            if (Math.Abs(dx) != r && Math.Abs(dy) != r) continue;
                            int px = cx + dx;
                            if (px < x0 || px > x1) continue;
                            if (data[(py * w + px) * 4 + 3] < 110) { start = py * w + px; break; }
                        }
                    }
                }
                if (start < 0) return null;
            }
            var visited = new byte[w * h];
            var queue = new int[w * h];
            int count = 1; queue[0] = start; visited[start] = 1;
            for (int i = 0; i < count; i++)
            {
                int p = queue[i], x = p % w, y = p / w;
                if (x > 0 && visited[p - 1]==0 && data[(p - 1) * 4 + 3] < 110) { visited[p - 1] = 1; queue[count++] = p - 1; }
                if (x + 1 < w && visited[p + 1]==0 && data[(p + 1) * 4 + 3] < 110) { visited[p + 1] = 1; queue[count++] = p + 1; }
                if (y > 0 && visited[p - w]==0 && data[(p - w) * 4 + 3] < 110) { visited[p - w] = 1; queue[count++] = p - w; }
                if (y + 1 < h && visited[p + w]==0 && data[(p + w) * 4 + 3] < 110) { visited[p + w] = 1; queue[count++] = p + w; }
            }
            // Only edge-connected transparency belongs to the exterior.
            for(int x=0;x<w;x++){MarkExterior(x,w,h,data,visited,queue);MarkExterior((h-1)*w+x,w,h,data,visited,queue);}
            for(int y=0;y<h;y++){MarkExterior(y*w,w,h,data,visited,queue);MarkExterior(y*w+w-1,w,h,data,visited,queue);}
            var maskBytes = new byte[w * h * 4];
            bool anyCut = false;
            for (int i = 0; i < w * h; i++)
            {
                if (visited[i]==2)
                {
                    maskBytes[i * 4 + 3] = 255;
                    anyCut = true;
                }
            }
            if (!anyCut) return null;
            var mask = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var bits = mask.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(maskBytes, 0, bits.Scan0, maskBytes.Length); }
            finally { mask.UnlockBits(bits); }
            return mask;
        }
        static void MarkExterior(int start,int w,int h,byte[] data,byte[] seen,int[] queue)
        {
            Func<int,bool> take=p=>{
                int i=p*4;
                if(seen[p]!=0 || data[i+3]>=110)return false;
                seen[p]=2;return true;
            };
            if(!take(start))return;
            int count=1;queue[0]=start;
            for(int i=0;i<count;i++)
            {
                int p=queue[i],x=p%w;
                if(x>0 && take(p-1))queue[count++]=p-1;
                if(x<w-1 && take(p+1))queue[count++]=p+1;
                if(p>=w && take(p-w))queue[count++]=p-w;
                if(p+w<w*h && take(p+w))queue[count++]=p+w;
            }
        }
        static void TakeClear(int p,byte[] data,int[] queue,ref int count)
        { if(data[p*4+3]<110) {data[p*4+3]=255;queue[count++]=p;} }

        public static Frame Prepare(Bitmap original, PointF? seed, RectangleF? manual, int tolerance)
        {
            var frame=new Frame {Image=Resize(original,0),Ready=true};
            if(manual.HasValue)
            {
                var r=manual.Value;
                int x0=Math.Max(0,Math.Min(original.Width-1,(int)Math.Floor(r.X*original.Width)));
                int y0=Math.Max(0,Math.Min(original.Height-1,(int)Math.Floor(r.Y*original.Height)));
                int x1=Math.Max(x0+1,Math.Min(original.Width,(int)Math.Ceiling((r.X+r.Width)*original.Width)));
                int y1=Math.Max(y0+1,Math.Min(original.Height,(int)Math.Ceiling((r.Y+r.Height)*original.Height)));
                var rect=Rectangle.FromLTRB(x0,y0,x1,y1);
                using(var g=Graphics.FromImage(frame.Image))
                { g.CompositingMode=CompositingMode.SourceCopy; using(var b=new SolidBrush(Color.Transparent)) g.FillRectangle(b,rect); }
                frame.Slot=new RectangleF(x0/(float)original.Width,y0/(float)original.Height,(x1-x0)/(float)original.Width,(y1-y0)/(float)original.Height);
                frame.Note="Custom opening applied."; return frame;
            }
            int w=original.Width,h=original.Height;
            var data=Bytes(original);
            RectangleF fallbackSlot=RectangleF.Empty;
            Bitmap fallbackCutout=null;
            if(!seed.HasValue)
            {
                bool enclosed; Bitmap cutout;
                var detected=Opening(original,out enclosed,out cutout);
                if(!detected.IsEmpty)
                {
                    int centerIdx=(h/2)*w+(w/2);
                    bool centerOpaque=data[centerIdx*4+3]>=110;
                    if(enclosed || !centerOpaque)
                    {
                        frame.Slot=detected; frame.Cutout=cutout;
                        frame.Note="Transparent opening detected."; return frame;
                    }
                    fallbackSlot=detected; fallbackCutout=cutout;
                }
            }
            var s=seed ?? new PointF(.5f,.5f);
            int start=Math.Min(w-1,Math.Max(0,(int)(s.X*w)))+w*Math.Min(h-1,Math.Max(0,(int)(s.Y*h)));
            int blue=data[start*4],green=data[start*4+1],red=data[start*4+2],alpha=data[start*4+3];
            var seen=new bool[w*h]; var queue=new int[w*h]; int count=0;
            if(alpha>=110)
            {
                count=1; queue[0]=start; seen[start]=true;
                for(int i=0;i<count;i++)
                {
                    int p=queue[i],x=p%w; data[p*4+3]=0;
                    if(x>0) TakeColor(p-1,data,seen,queue,ref count,red,green,blue,tolerance);
                    if(x+1<w) TakeColor(p+1,data,seen,queue,ref count,red,green,blue,tolerance);
                    if(p>=w) TakeColor(p-w,data,seen,queue,ref count,red,green,blue,tolerance);
                    if(p+w<queue.Length) TakeColor(p+w,data,seen,queue,ref count,red,green,blue,tolerance);
                }
            }
            if(count<Math.Max(1,w*h/100) || count>w*h*.985)
            {
                if(!fallbackSlot.IsEmpty)
                {
                    frame.Slot=fallbackSlot; frame.Cutout=fallbackCutout;
                    frame.Note="Transparent opening detected."; return frame;
                }
                if(fallbackCutout!=null) fallbackCutout.Dispose();
                frame.Ready=false; frame.Note="Pick the opening color or draw a rectangle"; frame.Slot=new RectangleF(0,0,1,1); return frame;
            }
            if(fallbackCutout!=null) fallbackCutout.Dispose();
            var bits=frame.Image.LockBits(new Rectangle(0,0,w,h),ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
            try { Marshal.Copy(data,0,bits.Scan0,data.Length); } finally {frame.Image.UnlockBits(bits);}
            bool finalEnclosed; Bitmap finalCutout;
            frame.Slot=Opening(frame.Image,out finalEnclosed,out finalCutout);
            frame.Cutout=finalCutout;
            frame.Ready=!frame.Slot.IsEmpty;
            frame.Note=frame.Ready?"Matching background removed.":"Draw a rectangular opening.";
            return frame;
        }
        static void TakeColor(int p,byte[] data,bool[] seen,int[] queue,ref int count,int r,int g,int b,int tol)
        {
            if(seen[p]) return; seen[p]=true;
            if(data[p*4+3]>=110 && Math.Abs(data[p*4]-b)<=tol && Math.Abs(data[p*4+1]-g)<=tol && Math.Abs(data[p*4+2]-r)<=tol) queue[count++]=p;
        }

        public static bool Rotated(Frame frame, Bitmap photo,int mode)
        { return RotatesAspect(frame,photo==null?0:photo.Width/(double)photo.Height,mode); }
        static bool RotatesAspect(Frame frame,double aspect,int mode)
        { return mode==2 || mode==4 || ((mode==1 || mode==3) && aspect>0 && (frame.Image.Width>frame.Image.Height)!=(aspect>1) && frame.Image.Width!=frame.Image.Height && aspect!=1); }

        // Preserve the proportions of corner artwork. Repeat a low-coverage
        // line inside the opening to extend the shorter side of the frame.
        static Frame ResizedFrame(Frame frame,int w,int h)
        {
            int fw=frame.Image.Width,fh=frame.Image.Height;
            bool vertical=w*(double)fh<=h*(double)fw;
            int baseW=vertical?w:Math.Max(1,Math.Min(w,(int)Math.Round(fw*(double)h/fh)));
            int baseH=vertical?Math.Max(1,Math.Min(h,(int)Math.Round(fh*(double)w/fw))):h;
            using(var scaled=ResizeTo(frame.Image,baseW,baseH,true))
            {
                int length=vertical?scaled.Height:scaled.Width,cross=vertical?scaled.Width:scaled.Height;
                var slot=frame.Slot;
                double start=vertical?slot.Y:slot.X,span=vertical?slot.Height:slot.Width;
                int low=(int)Clamp(Math.Floor((start+.2*span)*length),0,length-1);
                int high=(int)Clamp(Math.Floor((start+.8*span)*length),low,length-1);
                int seam=low; double best=double.MaxValue,middle=(start+span/2)*length;
                var pixels=Bytes(scaled);
                for(int line=low;line<=high;line++)
                {
                    long ink=0;
                    for(int i=0;i<cross;i++)ink+=pixels[4*(vertical?line*cross+i:i*length+line)+3];
                    double score=ink+Math.Abs(line+.5-middle)/length;
                    if(score<best){best=score;seam=line;}
                }
                int extra=(vertical?h:w)-length;
                Func<double,float> map=v=>(float)((v*length+extra*Clamp(v*length-seam,0,1))/(length+extra));
                Func<RectangleF,RectangleF> mapOpening=s=>vertical
                    ? RectangleF.FromLTRB(s.Left,map(s.Top),s.Right,map(s.Bottom))
                    : RectangleF.FromLTRB(map(s.Left),s.Top,map(s.Right),s.Bottom);
                var next=new Frame {Ready=frame.Ready,Note=frame.Note,Slot=mapOpening(slot)};
                if(frame.Ready && !slot.IsEmpty)next.ProtectedSlot=mapOpening(GetProtectedSlot(frame));
                try
                {
                    next.Image=ExtendLine(scaled,w,h,vertical,seam);
                    if(frame.Cutout!=null)using(var mask=ResizeTo(frame.Cutout,baseW,baseH,true))next.Cutout=ExtendLine(mask,w,h,vertical,seam);
                    return next;
                }
                catch {next.Dispose();throw;}
            }
        }

        static Bitmap ExtendLine(Bitmap source,int w,int h,bool vertical,int seam)
        {
            var output=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            using(var g=Graphics.FromImage(output))
            using(var attributes=new ImageAttributes())
            {
                g.CompositingMode=CompositingMode.SourceCopy;
                g.InterpolationMode=InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode=PixelOffsetMode.Half;
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                int length=vertical?source.Height:source.Width,extra=(vertical?h:w)-length;
                Action<int,int,int,int> strip=(from,to,count,destCount)=>{
                    if(count==0)return;
                    var dst=vertical?new Rectangle(0,to,w,destCount):new Rectangle(to,0,destCount,h);
                    var src=vertical?new Rectangle(0,from,w,count):new Rectangle(from,0,count,h);
                    g.DrawImage(source,dst,src.X,src.Y,src.Width,src.Height,GraphicsUnit.Pixel,attributes);
                };
                strip(0,0,seam,seam);
                strip(seam,seam,1,extra+1);
                strip(seam+1,seam+extra+1,length-seam-1,length-seam-1);
            }
            return output;
        }

        static unsafe void ApplyCutout(Bitmap result, Bitmap cutout, bool rot)
        {
            int rw=result.Width, rh=result.Height, cw=cutout.Width, ch=cutout.Height;
            var rBits=result.LockBits(new Rectangle(0,0,rw,rh),ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
            try
            {
                var cBits=cutout.LockBits(new Rectangle(0,0,cw,ch),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
                try
                {
                    for(int y=0;y<rh;y++)
                    {
                        byte* rRow=(byte*)rBits.Scan0+y*rBits.Stride;
                        for(int x=0;x<rw;x++,rRow+=4)
                        {
                            if(rRow[3]==0) continue;
                            double u=(x+.5)/rw, v=(y+.5)/rh;
                            int cx, cy;
                            if(rot)
                            {
                                cx=Math.Min(cw-1,Math.Max(0,(int)(v*cw)));
                                cy=Math.Min(ch-1,Math.Max(0,(int)((1-u)*ch)));
                            }
                            else
                            {
                                cx=Math.Min(cw-1,Math.Max(0,(int)(u*cw)));
                                cy=Math.Min(ch-1,Math.Max(0,(int)(v*ch)));
                            }
                            byte* cPix=(byte*)cBits.Scan0+cy*cBits.Stride+cx*4;
                            if(cPix[3]>=128) { rRow[0]=0; rRow[1]=0; rRow[2]=0; rRow[3]=0; }
                        }
                    }
                } finally { cutout.UnlockBits(cBits); }
            } finally { result.UnlockBits(rBits); }
        }

        static RectangleF GroupCrop(Photo photo,double? panY=null)
        {
            double aspect=photo.SourceAspect;
            var faces=photo.Faces;
            double leftFace=faces.Length>0?faces.Min(f=>f.Left):0,rightFace=faces.Length>0?faces.Max(f=>f.Right):1;
            bool wideGroup=aspect>1 && faces.Length>=6 && rightFace-leftFace>=.35;
            bool trimSides=photo.GroupSides && wideGroup && faces.Length>=12;
            double left=trimSides?Clamp(leftFace-.12,0,.12):0,right=trimSides?Clamp(rightFace+.12,.88,1):1;
            if(aspect<=0 || aspect>=2 || aspect==1)return RectangleF.FromLTRB((float)left,0,(float)right,1);
            double trimLimit=trimSides?.28:.20;
            double cap=aspect>1?Math.Min(trimLimit,1-aspect*(right-left)/2):Clamp(1-aspect/.92,0,.20);
            double safe=wideGroup?Clamp(faces.Min(f=>f.Y-Math.Max(.18,2*f.Height)),0,cap):0;
            return RectangleF.FromLTRB((float)left,(float)Clamp(safe+(panY??photo.PanY)*cap,0,cap),(float)right,1);
        }
        public static int ResolveFit(Frame frame,Photo photo,int orientation,out string reason)
        {
            PointF? center;
            return ResolveFit(frame,photo,orientation,out reason,out center);
        }
        static double? CropCenter(double discard,double firstRoom,double lastRoom,double firstFace,double lastFace,double padding)
        {
            if(discard<=0)return .5;
            if(discard<=.012 && firstFace>=discard*.5 && 1-lastFace>=discard*.5)return .5;
            if(discard>.12)return null;
            double first=Math.Min(firstRoom,Math.Max(0,firstFace-padding));
            double last=Math.Min(lastRoom,Math.Max(0,1-lastFace-padding));
            if(first+last<discard)return null;
            double start=Math.Max(discard-last,Math.Min(first,discard/2));
            return start+(1-discard)/2;
        }
        static int ResolveFit(Frame frame,Photo photo,int orientation,out string reason,out PointF? autoCrop)
        {
            reason=null;
            autoCrop=null;
            if(photo.Fit!=4)return photo.Fit;
            if(frame==null || !frame.Ready)
            {
                reason="Choose a frame to evaluate the fit.";
                return 3;
            }
            bool adapt=orientation==1 || orientation==3;
            reason="Preserve photo · protect image edges";
            if(photo.PanX!=0 || photo.PanY!=0 || photo.Zoom!=1 || photo.Roll!=0 || photo.Tilt!=0)
            {
                if(adapt && GroupCrop(photo,0).Top>=.055)
                {
                    reason="Group · protected headroom crop";
                    return 2;
                }
                reason="Preserve photo · keep edited edges in view";
                return 3;
            }
            if(adapt && GroupCrop(photo).Top>=.055)
            {
                reason="Group · room above a wide group";
                return 2;
            }
            double aspect=photo.SourceAspect;
            if(aspect<=0 || photo.CropRoom==null || frame.Cutout!=null)return 3;
            bool rot=RotatesAspect(frame,aspect,orientation);
            if(rot && (orientation==3 || orientation==4))
            {
                if(frame.Image.Width!=frame.Image.Height)
                    frame=frame.Upright??(frame.Upright=ResizedFrame(frame,frame.Image.Height,frame.Image.Width));
                rot=false;
            }
            int w=rot?frame.Image.Height:frame.Image.Width,h=rot?frame.Image.Width:frame.Image.Height;
            var slot=GetProtectedSlot(frame);
            double ratio=rot?slot.Height*w/(slot.Width*h):slot.Width*w/(slot.Height*h);
            double dx=1-Math.Min(1,ratio/aspect),dy=1-Math.Min(1,aspect/ratio);
            var room=photo.CropRoom;
            var faces=photo.Faces;
            double? cx=CropCenter(dx,room[0],room[2],faces.Length==0?1:faces.Min(f=>f.Left),faces.Length==0?0:faces.Max(f=>f.Right),.025);
            double? cy=CropCenter(dy,room[1],room[3],faces.Length==0?1:faces.Min(f=>f.Top),faces.Length==0?0:faces.Max(f=>f.Bottom),.04);
            if(cx.HasValue && cy.HasValue)
            {
                autoCrop=new PointF((float)cx.Value,(float)cy.Value);
                reason="Fill opening · trim clear edges only";
                return 0;
            }
            reason=adapt?"Adapt frame · fill the opening with the full photo":"Fit inside · keep the full photo in the fixed frame";
            return 3;
        }
        static Frame GroupFrame(Frame frame,double aspect,int maxWidth,int maxHeight)
        {
            int fw=frame.Image.Width,fh=frame.Image.Height;
            var s=GetProtectedSlot(frame);
            double sw=fw*(double)s.Width,sh=fh*(double)s.Height;
            double wide=fw+Math.Max(0,sh*aspect-sw),high=fh+Math.Max(0,sw/aspect-sh);
            double scale=Math.Min(Math.Sqrt((fw/wide)*(fh/high)),Math.Min(maxWidth/wide,maxHeight/high));
            int w=Math.Max(1,(int)Math.Round(wide*scale)),h=Math.Max(1,(int)Math.Round(high*scale));
            if(w==fw && h==fh)return frame;
            if(frame.Group==null || frame.Group.Image.Width!=w || frame.Group.Image.Height!=h)
            {
                var next=ResizedFrame(frame,w,h);
                if(frame.Group!=null)frame.Group.Dispose();
                frame.Group=next;
            }
            return frame.Group;
        }
        public static Bitmap Render(Frame frame,Bitmap photo,Photo settings,IList<Logo> logos,int orientation,int limit)
        {
            Size fullSize;
            return RenderSized(frame,photo,settings,logos,orientation,limit,out fullSize);
        }
        static RectangleF GetProtectedSlot(Frame frame)
        {
            if(!frame.ProtectedSlot.HasValue)
            {
                int w=frame.Image.Width,h=frame.Image.Height;
                var area=ReserveFooter(frame.Image,OpeningPixels(frame.Slot,w,h,false),w,h,false);
                frame.ProtectedSlot=new RectangleF(area.X/(float)w,area.Y/(float)h,area.Width/(float)w,area.Height/(float)h);
            }
            return frame.ProtectedSlot.Value;
        }
        static Rectangle OpeningPixels(RectangleF r,int w,int h,bool rot)
        {
            if(rot)r=new RectangleF(1-r.Bottom,r.X,r.Height,r.Width);
            return Rectangle.FromLTRB(Math.Max(0,(int)Math.Floor(r.X*w)),Math.Max(0,(int)Math.Floor(r.Y*h)),
               Math.Min(w,(int)Math.Ceiling(r.Right*w)),Math.Min(h,(int)Math.Ceiling(r.Bottom*h)));
        }
        public static Bitmap RenderSized(Frame frame,Bitmap photo,Photo settings,IList<Logo> logos,int orientation,int limit,out Size fullSize)
        {
            bool rot=settings!=null && settings.SourceAspect>0?RotatesAspect(frame,settings.SourceAspect,orientation):Rotated(frame,photo,orientation);
            bool upright=orientation==3 || orientation==4;
            string reason;
            PointF? autoCrop=null;
            int fit=photo!=null?ResolveFit(frame,settings,orientation,out reason,out autoCrop):3;
            bool automatic=photo!=null && settings.Fit==4;
            bool protectedFit=photo!=null && frame.Ready && (fit==2 || fit==3);
            if(protectedFit && (orientation==1 || orientation==3))
            {
                double aspect=settings.SourceAspect>0?settings.SourceAspect:photo.Width/(double)photo.Height;
                if(fit==2)
                {
                    var crop=GroupCrop(settings);
                    aspect*=crop.Width/crop.Height;
                }
                int maxW=settings.SourceSize.IsEmpty?photo.Width:settings.SourceSize.Width;
                int maxH=settings.SourceSize.IsEmpty?photo.Height:settings.SourceSize.Height;
                frame=GroupFrame(frame,rot&&!upright?1/aspect:aspect,rot&&!upright?maxH:maxW,rot&&!upright?maxW:maxH);
                if(upright)rot=false;
            }
            else if(rot && upright)
            {
                if(frame.Image.Width!=frame.Image.Height)
                    frame=frame.Upright??(frame.Upright=ResizedFrame(frame,frame.Image.Height,frame.Image.Width));
                rot=false;
            }
            int fw=rot?frame.Image.Height:frame.Image.Width, fh=rot?frame.Image.Width:frame.Image.Height;
            fullSize=new Size(fw,fh);
            double k=limit>0?Math.Min(1,limit/(double)Math.Max(fw,fh)):1;
            int w=Math.Max(1,(int)Math.Round(fw*k)),h=Math.Max(1,(int)Math.Round(fh*k));
            var result=new Bitmap(w,h,PixelFormat.Format32bppArgb);
            var slot=OpeningPixels(frame.Ready && (protectedFit || automatic)?GetProtectedSlot(frame):frame.Slot,w,h,rot);
            if(photo!=null && frame.Ready && slot.Width>0 && slot.Height>0)
            {
                using(var background=Graphics.FromImage(result))background.Clear(Color.FromArgb(32,38,36));
                PaintPhoto(result,slot,photo,settings,fit,autoCrop);
                if(frame.Cutout!=null) ApplyCutout(result,frame.Cutout,rot);
            }
            using(var g=Graphics.FromImage(result))
            {
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                if(rot) {g.TranslateTransform(w,0);g.RotateTransform(90);}
                Draw(g,frame.Image,new RectangleF(0,0,rot?h:w,rot?w:h)); g.ResetTransform();
                g.SmoothingMode=SmoothingMode.AntiAlias;
                if(logos.Count>0)
                    using(var artwork=ArtworkMap(frame.Image,rot))
                        PlaceLogos(g,logos,w,h,artwork);
            }
            return result;
        }

        static double Clamp(double v,double min,double max) {return Math.Max(min,Math.Min(max,v));}

        static unsafe void PaintPhoto(Bitmap output,Rectangle slot,Bitmap img,Photo p,int fit,PointF? autoCrop)
        {
            int iw=img.Width,ih=img.Height;
            bool protectedFit=fit==2 || fit==3;
            var crop=fit==2?GroupCrop(p):new RectangleF(0,0,1,1);
            int firstRow=(int)Math.Floor(ih*crop.Top),firstCol=(int)Math.Floor(iw*crop.Left),lastCol=(int)Math.Ceiling(iw*crop.Right);
            int photoHeight=ih-firstRow,photoWidth=lastCol-firstCol;
            double angle=p.Roll*Math.PI/180,cos=Math.Cos(angle),sin=Math.Sin(angle),persp=p.Tilt*.0035;
            double left=0,right=0,top=0,bottom=0;
            foreach(int signY in new[]{-1,1})foreach(int signX in new[]{-1,1})
            {
                double f=.5/(1+signY*persp),dx=signX*slot.Width*f,dy=signY*slot.Height*f;
                double x=cos*dx+sin*dy,y=-sin*dx+cos*dy;
                left=Math.Min(left,x);right=Math.Max(right,x);top=Math.Min(top,y);bottom=Math.Max(bottom,y);
            }
            double cover=Math.Max((right-left)/iw,(bottom-top)/ih),contain=Math.Min(slot.Width/(double)iw,slot.Height/(double)ih);
            double scale=(fit==1?contain:cover)*p.Zoom;
            double cx=firstCol+photoWidth*.5,cy=firstRow+photoHeight*.5;
            if(autoCrop.HasValue)
            {
                cx=autoCrop.Value.X*iw;cy=autoCrop.Value.Y*ih;
            }
            else if(p.Faces.Length>0 && fit==0)
            {
                var faces=p.Faces.Aggregate(RectangleF.Union);
                // Keep cover scale so Fill opening never exposes dark bars on wide groups.
                cx=iw*.5+((faces.X+faces.Width*.5)*iw-iw*.5)*(p.Faces.Length==1?.45:1);
                cy=(faces.Y+faces.Height*.5)*ih+slot.Height*.14/scale;
            }
            if(protectedFit)
            {
                double safeW=slot.Width*(1-Math.Abs(persp)),safeH=slot.Height*(1-Math.Abs(persp));
                double drawW=Math.Abs(cos)*photoWidth+Math.Abs(sin)*photoHeight,drawH=Math.Abs(sin)*photoWidth+Math.Abs(cos)*photoHeight;
                scale=Math.Min(safeW/drawW,safeH/drawH)*Math.Min(1,p.Zoom);
                double shiftX=p.PanX*Math.Max(0,safeW/scale-drawW)/2;
                double shiftY=fit==3?p.PanY*Math.Max(0,safeH/scale-drawH)/2:0;
                cx-=cos*shiftX+sin*shiftY;
                cy-=-sin*shiftX+cos*shiftY;
            }
            else
            {
                cx=((right-left)/scale<=iw+.001?Clamp(cx,-left/scale,iw-right/scale):iw*.5)+p.PanX*iw*.5;
                cy=((bottom-top)/scale<=ih+.001?Clamp(cy,-top/scale,ih-bottom/scale):ih*.5)+p.PanY*ih*.5;
            }
            var src=img.LockBits(new Rectangle(0,0,iw,ih),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
            try
            {
                var dest=output.LockBits(slot,ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
                try
                {
                    for(int y=0;y<slot.Height;y++)
                    {
                        byte* row=(byte*)dest.Scan0+y*dest.Stride;
                        double ny=(y+.5)/slot.Height-.5, factor=1/(1+ny*2*persp),dy=ny*slot.Height*factor/scale;
                        for(int x=0;x<slot.Width;x++,row+=4)
                        {
                            double dx=(x+.5-slot.Width*.5)*factor/scale;
                            double sx=cx+cos*dx+sin*dy-.5,sy=cy-sin*dx+cos*dy-.5;
                            if(sx<firstCol-.5 || sy<firstRow-.5 || sx>lastCol-.5 || sy>ih-.5)
                            {row[0]=36;row[1]=38;row[2]=32;row[3]=255;continue;}
                            sx=Clamp(sx,firstCol,lastCol-1);sy=Clamp(sy,firstRow,ih-1);
                            int ix=(int)sx,iy=(int)sy;
                            byte* a=(byte*)src.Scan0+iy*src.Stride+ix*4;
                            byte* b=a+(ix+1<iw?4:0), c=a+(iy+1<ih?src.Stride:0),d=c+(b-a);
                            double u=sx-ix,v=sy-iy;
                            for(int j=0;j<4;j++) row[j]=(byte)((a[j]+(b[j]-a[j])*u)*(1-v)+(c[j]+(d[j]-c[j])*u)*v+.5);
                        }
                    }
                } finally {output.UnlockBits(dest);}
            } finally {img.UnlockBits(src);}
        }

        static Bitmap ArtworkMap(Bitmap image,bool rotate)
        {
            var map=Resize(image,360);
            if(rotate)map.RotateFlip(RotateFlipType.Rotate90FlipNone);
            return map;
        }
        static Rectangle ReserveFooter(Bitmap image,Rectangle slot,int w,int h,bool rotate)
        {
            using(var art=ArtworkMap(image,rotate))
            {
                var data=Bytes(art);
                int x0=(int)Math.Ceiling((slot.Left+.04*slot.Width)*art.Width/w);
                int x1=(int)Math.Floor((slot.Left+.96*slot.Width)*art.Width/w);
                int start=(int)Math.Ceiling((slot.Top+.86*slot.Height)*art.Height/h);
                int end=(int)Math.Floor(slot.Bottom*(double)art.Height/h)-2;
                for(int y=start;y<end;y++)
                {
                    int ink=0;
                    for(int x=x0;x<x1;x++)if(data[(y*art.Width+x)*4+3]>=180)ink++;
                    if(ink>(x1-x0)*.025 && ink<(x1-x0)*.30)
                        return Rectangle.FromLTRB(slot.Left,slot.Top,slot.Right,
                            Math.Max(slot.Top+1,(int)Math.Ceiling((y-2)*(double)h/art.Height)));
                }
                return slot;
            }
        }
        static void PlaceLogos(Graphics g,IList<Logo> logos,int w,int h,Bitmap artwork)
        {
            // Fixed layout is evaluated in canvas coordinates, independent of photo content.
            var occupied=new List<RectangleF>();
            var ink=Bytes(artwork);
            var rects=new RectangleF[logos.Count];
            foreach(int index in Enumerable.Range(0,logos.Count).OrderBy(i=>logos[i].Position==0?1:0))
            {
                var l=logos[index]; float pad=l.Plate==0?0:Math.Min(w,h)*.012f,margin=Math.Min(w,h)*.027f;
                double scale=Math.Min(w*l.Size/l.Image.Width,h*l.Size/l.Image.Height);
                float bw=(float)(l.Image.Width*scale)+2*pad,bh=(float)(l.Image.Height*scale)+2*pad;
                var candidates=new List<RectangleF>();
                for(int band=0;band<Math.Max(1,logos.Count);band++)
                {
                    float by=margin+band*(bh+margin);
                    if(by+bh>h-margin && band>0) break;
                    candidates.Add(new RectangleF(w-margin-bw,h-by-bh,bw,bh)); candidates.Add(new RectangleF(margin,h-by-bh,bw,bh));
                    candidates.Add(new RectangleF(w-margin-bw,by,bw,bh)); candidates.Add(new RectangleF(margin,by,bw,bh));
                }
                // Horizontal edge candidates (bottom and top) when vertical bands fill up.
                float midX=(w-bw)*.5f;
                if(midX>margin && midX+bw<w-margin)
                {
                    candidates.Add(new RectangleF(midX,h-margin-bh,bw,bh));
                    candidates.Add(new RectangleF(midX,margin,bw,bh));
                }
                for(int col=1;col<=Math.Max(1,logos.Count);col++)
                {
                    float bxR=w-margin-bw-col*(bw+margin);
                    float bxL=margin+col*(bw+margin);
                    if(bxR<margin && bxL+bw>w-margin) break;
                    if(bxR>=margin) { candidates.Add(new RectangleF(bxR,h-margin-bh,bw,bh)); candidates.Add(new RectangleF(bxR,margin,bw,bh)); }
                    if(bxL+bw<=w-margin) { candidates.Add(new RectangleF(bxL,h-margin-bh,bw,bh)); candidates.Add(new RectangleF(bxL,margin,bw,bh)); }
                }
                Func<RectangleF,double> placementCost=corner=>{
                    double cost=occupied.Sum(o=>{var over=RectangleF.Intersect(o,corner);return over.Width*over.Height;});
                    int aw=artwork.Width,ah=artwork.Height;
                    int x0=Math.Max(0,(int)Math.Floor(corner.Left*aw/w)),x1=Math.Min(aw,(int)Math.Ceiling(corner.Right*aw/w));
                    int y0=Math.Max(0,(int)Math.Floor(corner.Top*ah/h)),y1=Math.Min(ah,(int)Math.Ceiling(corner.Bottom*ah/h));
                    long alpha=0;
                    for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)alpha+=ink[(y*aw+x)*4+3];
                    return cost+2*alpha/255.0*w*h/(aw*ah);
                };
                var rect=l.Position==5?new RectangleF((float)(l.X*(w-bw)),(float)(l.Y*(h-bh)),bw,bh):
                    l.Position>0?candidates[l.Position-1]:candidates.OrderBy(placementCost).First();
                rects[index]=rect; occupied.Add(rect);
            }
            for(int i=0;i<logos.Count;i++)
            {
                var l=logos[i];var rect=rects[i];float pad=l.Plate==0?0:Math.Min(w,h)*.012f;
                if(l.Plate>0)
                {
                    Color color=l.Plate==1?(IsLight(l.Image)?Color.FromArgb(245,30,36,42):Color.FromArgb(245,255,255,255)):
                        l.Plate==2?Color.White:Color.FromArgb(30,36,42);
                    using(var brush=new SolidBrush(color)) g.FillRectangle(brush,rect);
                }
                rect.Inflate(-pad,-pad);Draw(g,l.Image,rect);
            }
        }
        static bool IsLight(Bitmap logo)
        {
            double total=0,weight=0;
            for(int y=0;y<logo.Height;y+=Math.Max(1,logo.Height/24))
                for(int x=0;x<logo.Width;x+=Math.Max(1,logo.Width/24))
                {var c=logo.GetPixel(x,y);total+=(.2126*c.R+.7152*c.G+.0722*c.B)*c.A;weight+=c.A;}
            return weight>0 && total/weight>145;
        }
    }
}
