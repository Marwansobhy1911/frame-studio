using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;
using WpfImage = System.Windows.Controls.Image;
using Point = System.Windows.Point;

[assembly: AssemblyTitle("Frame Studio")]
[assembly: AssemblyProduct("Frame Studio")]
[assembly: AssemblyDescription("Desktop photo framing and batch export")]
[assembly: AssemblyVersion("1.0.0.0")]

namespace FrameStudio
{
    internal sealed class Studio
    {
        readonly Window win;
        readonly List<Photo> photos=new List<Photo>();
        readonly List<Logo> logos=new List<Logo>();
        readonly DispatcherTimer timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(70) };
        Frame frame;
        Bitmap original, previewPhoto;
        Photo cached;
        Tuple<Photo,ListBoxItem,int> removedPhoto;
        bool syncing,busy,cancel;
        int pick;
        PointF? seed,first;
        RectangleF? manual;
        static readonly string Filter="Image files|*.png;*.jpg;*.jpeg;*.jfif;*.bmp;*.tif;*.tiff|All files|*.*";

        [STAThread] static void Main()
        {
            var app=new Application();
            try
            {
                using(var s=Assembly.GetExecutingAssembly().GetManifestResourceStream("Studio.xaml"))
                {
                    var window=(Window)XamlReader.Load(s); new Studio(window); app.Run(window);
                }
            }
            catch(Exception e) {MessageBox.Show(e.GetBaseException().Message,"Frame Studio");}
        }

        T E<T>(string name) where T:FrameworkElement {return (T)win.FindName(name);}
        void On(string name,Action action) {E<Button>(name).Click+=(s,e)=>action();}
        void Note(string message) {E<TextBlock>("Status").Text=message;}
        Photo Current {get {int i=E<ListBox>("Strip").SelectedIndex;return i>=0 && i<photos.Count?photos[i]:null;}}
        Logo CurrentLogo {get {return E<ComboBox>("LogoList").SelectedItem as Logo;}}
        int Choice(string id) {return E<ComboBox>(id).SelectedIndex;}
        int FrameOrientation()
        {
            int mode=Choice("Orientation");
            return mode>0 && E<CheckBox>("UprightArtwork").IsChecked==true?mode+2:mode;
        }
        double Value(string id) { return E<Slider>(id).Value; }
        static string[] Choose(bool multi,string title)
        {
            var dlg=new OpenFileDialog { Filter=Filter, Multiselect=multi, Title=title };
            return dlg.ShowDialog()==true?dlg.FileNames:new string[0];
        }

        internal Studio(Window w)
        {
            win=w;
            using(var icon=Assembly.GetExecutingAssembly().GetManifestResourceStream("FrameStudio.ico"))
            {
                var frames=new IconBitmapDecoder(icon,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames;
                win.Icon=frames.Last();E<WpfImage>("BrandIcon").Source=frames.Last();
            }
            timer.Tick+=(s,e)=>{timer.Stop();SafePreview();};
            On("Start",OpenFrame); On("OpenFrame",OpenFrame);
            On("AddPhotos",ImportPhotos); On("AddStrip",ImportPhotos); On("AddLogos",ImportLogos);
            On("PickColor",()=>StartPick(1)); On("PickRect",()=>StartPick(2));
            On("ResetMask",async ()=>{seed=null;manual=null;await ApplyMaskAsync();});
            On("Export",ExportBatch); On("CancelWork",()=>{cancel=true;Note("Finishing the current file…");});
            On("ResetPhoto",()=>{var p=Current;if(p==null)return;p.PanX=p.PanY=p.Roll=p.Tilt=0;p.Zoom=1;p.GroupSides=true;p.Fit=4;SyncPhoto();Queue();});
            On("AutoAngle",()=>{var p=Current;if(p==null)return;p.Roll=p.SuggestedRoll;p.Tilt=p.SuggestedTilt;SyncPhoto();Queue();});
            On("RemovePhoto",()=>RemovePhoto(Current)); On("RemoveLogo",RemoveLogo);On("UndoPhoto",UndoPhoto);
            E<CheckBox>("GroupSides").Click+=(s,e)=>{var p=Current;if(p!=null){p.GroupSides=E<CheckBox>("GroupSides").IsChecked==true;SyncFit();Queue();}};
            E<ListBox>("Strip").SelectionChanged+=(s,e)=>{SyncPhoto();Queue();};
            E<ComboBox>("LogoList").SelectionChanged+=(s,e)=>SyncLogo();
            E<ComboBox>("Orientation").SelectionChanged+=(s,e)=>{SyncFit();Queue();};
            E<CheckBox>("UprightArtwork").Click+=(s,e)=>{SyncFit();Queue();};
            E<ComboBox>("Fit").SelectionChanged+=(s,e)=>PhotoChanged();
            foreach(var id in new[]{"Zoom","PanX","PanY","Roll","Tilt"}) E<Slider>(id).ValueChanged+=(s,e)=>PhotoChanged();
            foreach(var id in new[]{"Position","Plate"}) E<ComboBox>(id).SelectionChanged+=(s,e)=>LogoChanged();
            E<Slider>("LogoSize").ValueChanged+=(s,e)=>LogoChanged();
            foreach(var id in new[]{"LogoX","LogoY"}) E<TextBox>(id).TextChanged+=(s,e)=>LogoChanged();
            E<Slider>("Tolerance").AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,new System.Windows.Controls.Primitives.DragCompletedEventHandler((s,e)=>UpdateTolerance()));
            E<Slider>("Tolerance").PreviewMouseLeftButtonUp+=(s,e)=>UpdateTolerance();
            E<Slider>("Tolerance").KeyUp+=(s,e)=>UpdateTolerance();
            E<Grid>("Stage").MouseLeftButtonDown+=StageClick;
            E<Grid>("Stage").Drop+=async (sender,e)=>{
                if(busy || !e.Data.GetDataPresent(DataFormats.FileDrop))return;
                var paths=(string[])e.Data.GetData(DataFormats.FileDrop);
                if(paths.Length==0)return;
                if(frame!=null)await LoadPhotos(paths);
                else if(paths.Length==1)await LoadFrameAsync(paths[0]);
                else Note("Open one frame first, then drop your photos.");
            };
            E<StackPanel>("FrameDropZone").Drop+=async (sender,e)=>{
                if(busy || !e.Data.GetDataPresent(DataFormats.FileDrop))return;
                var paths=(string[])e.Data.GetData(DataFormats.FileDrop);
                if(paths.Length==1)await LoadFrameAsync(paths[0]);
                else if(paths.Length>1)Note("Drop one frame image to replace the current frame.");
            };
            E<Grid>("Stage").MouseMove+=(s,e)=>DrawGuide(e.GetPosition(E<Grid>("Stage")));
            E<TabControl>("Tabs").SelectionChanged+=(s,e)=>{if(e.OriginalSource==s && pick!=0){StopPick();Queue();}};
            win.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape && pick!=0){StopPick();Queue();Note("Selection canceled.");}};
            E<ListBox>("Strip").PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Delete){RemovePhoto(Current);e.Handled=true;}};
            win.Closing+=(s,e)=>{if(busy){cancel=true;e.Cancel=true;Note("Finishing the current file. You can close the window when it completes.");}};
            win.Closed+=(s,e)=>{timer.Stop();if(original!=null)original.Dispose();if(frame!=null)frame.Dispose();if(previewPhoto!=null)previewPhoto.Dispose();foreach(var l in logos)l.Image.Dispose();};
            SyncPhoto();SyncLogo();Controls();
        }

        void Controls()
        {
            E<Button>("Export").IsEnabled=!busy && frame!=null && frame.Ready && photos.Count>0;
            foreach(var id in new[]{"PickColor","PickRect","ResetMask"}) E<Button>(id).IsEnabled=frame!=null;
            E<TextBlock>("Count").Text="Photo tray ("+photos.Count+")";
            E<TextBlock>("EmptyTray").Visibility=photos.Count==0?Visibility.Visible:Visibility.Collapsed;
            E<TextBlock>("ActiveName").Text=Current==null?"":Current.ToString();
            E<Button>("UndoPhoto").Visibility=removedPhoto==null?Visibility.Collapsed:Visibility.Visible;
        }
        void SetBusy(bool value)
        {
            busy=value;cancel=false;E<Grid>("Workspace").IsEnabled=!busy;E<ComboBox>("Format").IsEnabled=!busy;
            E<Button>("CancelWork").Visibility=busy?Visibility.Visible:Visibility.Collapsed;Controls();
        }
        void Queue() {timer.Stop();timer.Start();Controls();}
        void Fail(string action,Exception ex) {Note(action);MessageBox.Show(win,action+"\n"+ex.GetBaseException().Message,"Frame Studio",MessageBoxButton.OK,MessageBoxImage.Information);}

        async void OpenFrame()
        {
            if(busy)return;
            var paths=Choose(false,"Choose a frame");if(paths.Length==0)return;
            await LoadFrameAsync(paths[0]);
        }
        async Task LoadFrameAsync(string path)
        {
            if(busy)return;
            int tol=(int)Value("Tolerance");
            timer.Stop();
            SetBusy(true);
            Note("Loading frame "+Path.GetFileName(path)+"…");
            try
            {
                var loaded=await Task.Run(()=>{
                    var next=Engine.Load(path,0);
                    try { var prepared=Engine.Prepare(next,null,null,tol); return Tuple.Create(next,prepared); }
                    catch { next.Dispose(); throw; }
                });
                if(original!=null)original.Dispose(); if(frame!=null)frame.Dispose();
                original=loaded.Item1;frame=loaded.Item2;seed=null;manual=null;StopPick();
                E<TextBlock>("FrameName").Text=Path.GetFileName(path);MaskUpdated();
            } catch(Exception e){Fail("Could not open the frame",e);}
            finally {SetBusy(false);Queue();}
        }
        async Task ApplyMaskAsync()
        {
            if(original==null || busy)return;
            int tol=(int)Value("Tolerance");
            var currentSeed=seed; var currentManual=manual; var src=original;
            timer.Stop();
            SetBusy(true);
            Note("Preparing frame opening…");
            try
            {
                var next=await Task.Run(()=>Engine.Prepare(src,currentSeed,currentManual,tol));
                if(frame!=null)frame.Dispose();
                frame=next;StopPick();MaskUpdated();
            } catch(Exception e){Fail("Could not prepare the opening",e);}
            finally {SetBusy(false);Queue();}
        }
        void MaskUpdated()
        {
            E<TextBlock>("MaskNote").Text=frame.Note;Note(frame.Ready && photos.Count==0?"Frame ready. Add photos to the tray.":frame.Note);Queue();
        }
        async void UpdateTolerance() {if(frame!=null && !manual.HasValue && pick==0 && !busy) await ApplyMaskAsync();}
        void StartPick(int mode)
        {
            if(original==null)return;pick=mode;first=null;E<Grid>("Stage").Cursor=Cursors.Cross;
            Note(mode==1?"Click the opening color in the original frame. Press Esc to cancel.":"Click two opposite corners of the opening. Press Esc to cancel.");SafePreview();
        }
        void StopPick() {pick=0;first=null;E<Grid>("Stage").Cursor=null;E<Canvas>("Guide").Children.Clear();}
        Rect DisplayRect()
        {
            var stage=E<Grid>("Stage");
            double k=Math.Min(stage.ActualWidth/original.Width,stage.ActualHeight/original.Height);
            double w=original.Width*k,h=original.Height*k;
            return new Rect((stage.ActualWidth-w)/2,(stage.ActualHeight-h)/2,w,h);
        }
        async void StageClick(object sender,MouseButtonEventArgs e)
        {
            if(pick==0 || busy)return;var pos=e.GetPosition(E<Grid>("Stage"));var rect=DisplayRect();if(!rect.Contains(pos))return;
            var p=new PointF((float)((pos.X-rect.X)/rect.Width),(float)((pos.Y-rect.Y)/rect.Height));
            if(pick==1) {seed=p;manual=null;await ApplyMaskAsync();return;}
            if(!first.HasValue){first=p;Note("Click the opposite corner");return;}
            var a=first.Value;var region=RectangleF.FromLTRB(Math.Min(a.X,p.X),Math.Min(a.Y,p.Y),Math.Max(a.X,p.X),Math.Max(a.Y,p.Y));
            if(region.Width*original.Width<2 || region.Height*original.Height<2)return;
            manual=region;seed=null;await ApplyMaskAsync();
        }
        void DrawGuide(Point mouse)
        {
            if(!first.HasValue || pick!=2)return;
            var rect=DisplayRect();var a=first.Value;
            double x=rect.X+a.X*rect.Width,y=rect.Y+a.Y*rect.Height;
            var box=new System.Windows.Shapes.Rectangle {Width=Math.Abs(mouse.X-x),Height=Math.Abs(mouse.Y-y), Stroke=System.Windows.Media.Brushes.DeepSkyBlue,StrokeThickness=2,Fill=new SolidColorBrush(System.Windows.Media.Color.FromArgb(45,0,140,200))};
            Canvas.SetLeft(box,Math.Min(x,mouse.X));Canvas.SetTop(box,Math.Min(y,mouse.Y));
            var guide=E<Canvas>("Guide");guide.Children.Clear();guide.Children.Add(box);
        }

        static BitmapSource Source(Bitmap bmp)
        {
            var bits=bmp.LockBits(new Drawing.Rectangle(0,0,bmp.Width,bmp.Height),ImageLockMode.ReadOnly,Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var src=BitmapSource.Create(bmp.Width,bmp.Height,96,96,PixelFormats.Bgra32,null,bits.Scan0,bits.Stride*bmp.Height,bits.Stride);
                src.Freeze();return src;
            }finally{bmp.UnlockBits(bits);}
        }
        async void ImportPhotos()
        {
            var paths=Choose(true,"Choose photos");if(paths.Length==0)return;
            await LoadPhotos(paths);
        }
        async Task LoadPhotos(string[] paths)
        {
            SetBusy(true);int added=0;var errors=new List<string>();
            try
            {
                foreach(var path in paths)
                {
                    if(cancel)break;Note("Loading "+Path.GetFileName(path));
                    try
                    {
                        var p=new Photo{Path=path};
                        var thumb=await Task.Run(()=>{
                            Drawing.Size sourceSize;
                            using(var small=Engine.LoadSized(path,1800,out sourceSize))
                            {
                                p.SourceAspect=sourceSize.Width/(double)sourceSize.Height;
                                p.SourceSize=sourceSize;
                                Engine.EstimateGeometry(small,p);
                                try {p.Faces=Engine.FindFaces(small);p.FaceStatus=p.Faces.Length>0?"Faces detected: "+p.Faces.Length:"No faces detected.";}
                                catch(Exception){p.FaceStatus="Face detection is unavailable. Adjust the crop manually.";}
                                p.CropRoom=Engine.EstimateCropRoom(small);
                                p.Fit=4;
                                using(var t=Engine.Resize(small,108))return Source(t);
                            }
                        });
                        photos.Add(p);added++;
                        var strip=E<ListBox>("Strip");
                        var tile=new StackPanel{Orientation=Orientation.Horizontal};
                        tile.Children.Add(new WpfImage{Source=thumb,Width=52,Height=38,Stretch=Stretch.UniformToFill});
                        tile.Children.Add(new TextBlock{Text=p.ToString(),VerticalAlignment=VerticalAlignment.Center,
                            Margin=new Thickness(7,0,4,0),FontSize=12,MaxWidth=100,TextTrimming=TextTrimming.CharacterEllipsis});
                        var remove=new Button{Content="×",ToolTip="Remove "+p,Padding=new Thickness(7,3,7,3)};
                        System.Windows.Automation.AutomationProperties.SetName(remove,"Remove "+p);
                        remove.Click+=(s,e)=>RemovePhoto(p);
                        tile.Children.Add(remove);
                        strip.Items.Add(new ListBoxItem{Content=tile,ToolTip=p.ToString(),Padding=new Thickness(3),Margin=new Thickness(1)});
                        if(strip.SelectedIndex<0)strip.SelectedIndex=0;
                    } catch(Exception ex){errors.Add(Path.GetFileName(path)+" — "+ex.GetBaseException().Message);}
                }
                if(added>0)E<TabControl>("Tabs").SelectedIndex=1;
                Note("Photos added: "+added+(cancel?" • Import stopped":""));
                ShowErrors(errors);
            } finally {SetBusy(false);Queue();}
        }
        void ShowErrors(List<string> errors)
        {
            if(errors.Count>0)MessageBox.Show(win,"Files skipped: "+errors.Count+"\n"+string.Join("\n",errors.Take(8)),"Frame Studio");
        }
        void RemovePhoto(Photo photo)
        {
            int i=photos.IndexOf(photo);if(busy || i<0)return;
            var strip=E<ListBox>("Strip");
            int current=strip.SelectedIndex;
            removedPhoto=Tuple.Create(photo,(ListBoxItem)strip.Items[i],i);
            photos.RemoveAt(i);strip.Items.RemoveAt(i);
            strip.SelectedIndex=Math.Min(i<current?current-1:current,photos.Count-1);
            SyncPhoto();Queue();Note("Removed "+photo+" from the tray.");
        }
        void UndoPhoto()
        {
            if(busy || removedPhoto==null)return;
            var entry=removedPhoto;removedPhoto=null;
            var strip=E<ListBox>("Strip");
            photos.Insert(entry.Item3,entry.Item1);strip.Items.Insert(entry.Item3,entry.Item2);
            strip.SelectedIndex=entry.Item3;SyncPhoto();Queue();Note("Restored "+entry.Item1+".");
        }
        void SyncPhoto()
        {
            syncing=true;var p=Current;
            E<TextBlock>("FaceNote").Text=p==null?"Select a photo in the tray to edit its crop.":p.ToString()+"\n"+p.FaceStatus;
            E<TextBlock>("AngleNote").Text=p==null?"":p.HasGeometry?"Angle estimated from vertical edges.":"Adjust the angle manually when the scene has few vertical edges.";
            SyncFit();
            E<CheckBox>("GroupSides").IsChecked=p!=null && p.GroupSides;
            E<Button>("AutoAngle").IsEnabled=p!=null && p.HasGeometry;
            foreach(var id in new[]{"Fit","ResetPhoto","RemovePhoto"})E<FrameworkElement>(id).IsEnabled=p!=null;
            foreach(var id in new[]{"Zoom","PanX","PanY","Roll","Tilt"})E<FrameworkElement>(id).IsEnabled=p!=null;
            if(p!=null)
            {
                E<ComboBox>("Fit").SelectedIndex=p.Fit;E<Slider>("Zoom").Value=p.Zoom;E<Slider>("PanX").Value=p.PanX;E<Slider>("PanY").Value=p.PanY;E<Slider>("Roll").Value=p.Roll;E<Slider>("Tilt").Value=p.Tilt;
            }
            syncing=false;
        }
        void SyncFit()
        {
            var p=Current;string reason=null;
            bool group=p!=null && Engine.ResolveFit(frame,p,FrameOrientation(),out reason)==2;
            var status=E<TextBlock>("FitNote");
            status.Text=reason??"";
            status.Visibility=reason==null?Visibility.Collapsed:Visibility.Visible;
            E<CheckBox>("GroupSides").Visibility=group?Visibility.Visible:Visibility.Collapsed;
            E<TextBlock>("AngleNote").Text=group?"Use Vertical crop to adjust headroom.":p!=null && p.HasGeometry?"Angle estimated from vertical edges.":"";
        }
        void PhotoChanged()
        {
            var p=Current;if(syncing || p==null)return;
            bool changedFit=p.Fit!=Choice("Fit");
            p.Fit=Choice("Fit");p.PanX=Value("PanX");p.PanY=Value("PanY");p.Roll=Value("Roll");p.Tilt=Value("Tilt");p.Zoom=Value("Zoom");
            if(changedFit)SyncPhoto();else SyncFit();
            Queue();
        }
        void ImportLogos()
        {
            var errors=new List<string>();foreach(var path in Choose(true,"Choose logos"))
            {
                try {var l=new Logo{Name=Path.GetFileName(path),Image=Engine.Load(path,0)};logos.Add(l);E<ComboBox>("LogoList").Items.Add(l);E<ComboBox>("LogoList").SelectedItem=l;}
                catch(Exception ex){errors.Add(Path.GetFileName(path)+" — "+ex.GetBaseException().Message);}
            }
            ShowErrors(errors);Queue();
        }
        void RemoveLogo()
        {
            var l=CurrentLogo;if(l==null)return;logos.Remove(l);var list=E<ComboBox>("LogoList");list.Items.Remove(l);if(logos.Count>0)list.SelectedIndex=0;l.Image.Dispose();SyncLogo();Queue();
        }
        void SyncLogo()
        {
            syncing=true;var l=CurrentLogo;
            foreach(var id in new[]{"Position","Plate","LogoSize","RemoveLogo"})E<FrameworkElement>(id).IsEnabled=l!=null;
            if(l!=null)
            {
                E<ComboBox>("Position").SelectedIndex=l.Position;E<ComboBox>("Plate").SelectedIndex=l.Plate;E<Slider>("LogoSize").Value=l.Size;
                E<TextBox>("LogoX").Text=(l.X*100).ToString("0.##",CultureInfo.InvariantCulture);E<TextBox>("LogoY").Text=(l.Y*100).ToString("0.##",CultureInfo.InvariantCulture);
            }
            E<StackPanel>("Coords").Visibility=l!=null && l.Position==5?Visibility.Visible:Visibility.Collapsed;syncing=false;
        }
        static bool Percent(string text,out double value)
        {
            if(string.IsNullOrWhiteSpace(text)){value=0;return false;}
            string normalized=text.Trim().Replace(',','.');
            return double.TryParse(normalized,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out value) && value>=0 && value<=100;
        }
        void LogoChanged()
        {
            var l=CurrentLogo;if(syncing || l==null)return;
            l.Position=Choice("Position");l.Plate=Choice("Plate");l.Size=Value("LogoSize");
            E<StackPanel>("Coords").Visibility=l.Position==5?Visibility.Visible:Visibility.Collapsed;
            if(l.Position==5)
            {
                double x,y;if(!Percent(E<TextBox>("LogoX").Text,out x) || !Percent(E<TextBox>("LogoY").Text,out y))
                {Note("Enter coordinates from 0 to 100. Preview shows the last valid position.");Queue();return;}
                l.X=x/100;l.Y=y/100;Note("Logo position updated.");
            }
            Queue();
        }
        void SafePreview()
        {
            try
            {
                var preview=E<WpfImage>("Preview");E<StackPanel>("Empty").Visibility=frame==null?Visibility.Visible:Visibility.Collapsed;
                if(frame==null){preview.Source=null;return;}
                if(pick!=0){using(var small=Engine.Resize(original,1000))preview.Source=Source(small);return;}
                var p=Current;
                if(cached!=p)
                {
                    if(previewPhoto!=null){previewPhoto.Dispose();previewPhoto=null;}cached=null;
                    if(p!=null){previewPhoto=Engine.Load(p.Path,1600);cached=p;}
                }
                Drawing.Size fullSize;
                SyncFit();
                using(var rendered=Engine.RenderSized(frame,previewPhoto,p,logos,FrameOrientation(),1050,out fullSize))preview.Source=Source(rendered);
                E<TextBlock>("Dimensions").Text=fullSize.Width+" × "+fullSize.Height+" px";
            }catch(Exception e){E<WpfImage>("Preview").Source=null;Note("Preview failed • "+e.GetBaseException().Message);}
        }

        async void ExportBatch()
        {
            if(frame==null || !frame.Ready || photos.Count==0)return;
            string folder;using(var dialog=new Forms.FolderBrowserDialog {Description="Choose a folder for the finished photos",ShowNewFolderButton=true})
            {if(dialog.ShowDialog()!=Forms.DialogResult.OK)return;folder=dialog.SelectedPath;}
            StopPick();timer.Stop();SafePreview();int mode=FrameOrientation();bool jpg=Choice("Format")==1;int done=0;var errors=new List<string>();
            SetBusy(true);
            try
            {
                foreach(var p in photos)
                {
                    if(cancel)break;Note("Exporting "+(done+errors.Count+1)+" of "+photos.Count+" • "+p);
                    try {await Task.Run(()=>Save(frame,p,logos,mode,folder,jpg));done++;}
                    catch(Exception e){errors.Add(p+" — "+e.GetBaseException().Message);}
                }
                Note((cancel?"Export stopped. ":"")+"Saved "+done+" of "+photos.Count+" to "+folder);ShowErrors(errors);
            }finally{SetBusy(false);}
        }
        internal static string Save(Frame frame,Photo p,IList<Logo> logos,int mode,string folder,bool jpg)
        {
            string stem=Path.GetFileNameWithoutExtension(p.Path)+"_framed",ext=jpg?".jpg":".png";
            string tmp=Path.Combine(folder,"."+Guid.NewGuid().ToString("N")+".tmp");
            try
            {
                using(var photo=Engine.Load(p.Path,0))
                using(var composed=Engine.Render(frame,photo,p,logos,mode,0))
                {
                    if(jpg)
                    {
                        using(var flat=new Bitmap(composed.Width,composed.Height,Drawing.Imaging.PixelFormat.Format24bppRgb))
                        using(var g=Graphics.FromImage(flat))
                        using(var options=new EncoderParameters(1))
                        {g.Clear(Drawing.Color.White);g.DrawImageUnscaled(composed,0,0);options.Param[0]=new EncoderParameter(Drawing.Imaging.Encoder.Quality,95L);flat.Save(tmp,ImageCodecInfo.GetImageEncoders().First(c=>c.MimeType=="image/jpeg"),options);}
                    }else composed.Save(tmp,ImageFormat.Png);
                }
                for(int n=1;;n++)
                {
                    string path=Path.Combine(folder,stem+(n==1?"":"_"+n)+ext);
                    try {File.Move(tmp,path);return path;}catch(IOException){if(!File.Exists(path))throw;}
                }
            }finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
    }
}
