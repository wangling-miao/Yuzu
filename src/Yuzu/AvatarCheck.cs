using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Windows.Media.Media3D;

namespace Yuzu;

// Render just the imported mesh into memory, without including the desktop
// or camera preview. The same renderer is used by the wizard and overlay.
internal sealed class AvatarCheck
{
    internal sealed record Frame(BitmapSource Bitmap,byte[] Pixels,int Solid,int White,int Colorful)
    {
        public string Summary=>Solid==0 ? "没有可见像素" : $"彩色 {Colorful/(double)Solid:P1}　白色 {White/(double)Solid:P1}";
        public int ZeroAlphaRgb
        {
            get
            {
                int n=0;
                for(int i=0;i<Pixels.Length;i+=4)
                    if(Pixels[i+3]==0 && (Pixels[i]>0 || Pixels[i+1]>0 || Pixels[i+2]>0)) n++;
                return n;
            }
        }
        public string Detail=>$"opaque={Solid} white={White} color={Colorful} RGBwithZeroAlpha={ZeroAlphaRgb}";
        public int Changed(Frame other)
        {
            int changed=0;
            for(int i=0;i<Pixels.Length;i+=4)
                if(Math.Abs(Pixels[i]-other.Pixels[i])+Math.Abs(Pixels[i+1]-other.Pixels[i+1])+
                   Math.Abs(Pixels[i+2]-other.Pixels[i+2])+Math.Abs(Pixels[i+3]-other.Pixels[i+3])>36) changed++;
            return changed;
        }
        public bool Quadrants(out string text)
        {
            int w=Bitmap.PixelWidth,h=Bitmap.PixelHeight,l=w,r=0,top=h,bottom=0;
            for(int y=0;y<h;y++)
            for(int x=0;x<w;x++)
                if(Pixels[(y*w+x)*4+3]>245)
                {
                    l=Math.Min(l,x); r=Math.Max(r,x);
                    top=Math.Min(top,y); bottom=Math.Max(bottom,y);
                }
            if(l>=r || top>=bottom) { text="empty";return false; }
            List<string> colors=[];
            bool correct=true;
            for(int n=0;n<4;n++)
            {
                int x=l+(r-l)*(1+2*(n%2))/4,y=top+(bottom-top)*(1+2*(n/2))/4;
                int i=4*(x+w*y);
                int red=Pixels[i+2],green=Pixels[i+1],blue=Pixels[i];
                colors.Add($"{red}/{green}/{blue}");
                correct&=n switch {
                    0=>red>155 && green<110 && blue<110,
                    1=>green>155 && red<110 && blue<110,
                    2=>blue>155 && green<110 && red<110,
                    _=>red>155 && green>155 && blue<110
                };
            }
            text=string.Join(" ",colors);
            return correct;
        }
    }

    readonly Avatar avatar;
    readonly bool legacy;
    const int Side=480;
    public AvatarCheck(string path,bool legacy=false)
    {
        avatar=Glb.Load(path);
        this.legacy=legacy;
    }
    public Frame Render(Rig rig,bool markHand=false,bool markHead=false,int pixels=Side)
    {
        // WPF's synchronous bitmap channel is independent of the live
        // window compositor. Never mutate or reuse a mesh submitted to
        // that channel. Only CPU-side glTF data persists across poses.
        var scene=new Scene(squareSnapshot:true);
        var character=new ModelView(avatar);
        if(legacy)
        {
            // Diagnostic control for the generated test card, never applied
            // to a selected model in the app.
            foreach(GeometryModel3D piece in character.Model.Children)
            {
                if(piece.Material is not DiffuseMaterial { Brush:ImageBrush source }) continue;
                var brush=source.Clone();
                brush.ViewportUnits=BrushMappingMode.RelativeToBoundingBox;
                piece.Material=piece.BackMaterial=new EmissiveMaterial(brush);
            }
        }
        scene.Replace(character);
        scene.Set(rig,0,false);
        if(markHand || markHead)
        {
            // Diagnostic pass on a separate, never-shown scene. Change only
            // color on an example region, leaving geometry and Z intact.
            var nodes=avatar.Bones.Where(kv=>markHead?kv.Key=="head":kv.Key=="leftHand" ||
                kv.Key.StartsWith("left",StringComparison.Ordinal) &&
                new[]{"Thumb","Index","Middle","Ring","Little"}.Any(d=>kv.Key.Contains(d,StringComparison.Ordinal)))
                .Select(kv=>kv.Value).ToHashSet();
            for(int i=0;i<avatar.Parts.Length;i++)
            {
                var p=avatar.Parts[i];
                bool region=p.Skin is { } skin?
                    Enumerable.Range(0,p.Positions.Length).All(k=>nodes.Contains(skin.Joints[skin.Indices[k*4]])):
                    nodes.Contains(p.Node);
                if(region && character.Model.Children[i] is GeometryModel3D piece)
                    piece.Material=piece.BackMaterial=new DiffuseMaterial(Brushes.Magenta) {
                        AmbientColor=Colors.White, Color=Colors.Black
                    };
            }
        }
        character.Model.Freeze();
        return Pixels(scene,pixels);
    }

    // Two opaque test planes use exactly the desktop viewport, light and
    // camera. Swapping both submission order and depth isolates Z behavior.
    internal static Frame Depth(bool forward,bool reverse)
    {
        static GeometryModel3D Card(double size,double z,Brush brush)
        {
            var points=new Point3DCollection {new(-size,-size,z),new(size,-size,z),new(size,size,z),new(-size,size,z)};
            var shape=new MeshGeometry3D {
                Positions=points,TriangleIndices=new Int32Collection {0,1,2,0,2,3},
                TextureCoordinates=new PointCollection { new(0,1),new(1,1),new(1,0),new(0,0) }
            };
            // Match the unlit glTF pipeline, including the ambient term.
            var paint=new DiffuseMaterial(brush) { AmbientColor=Colors.White, Color=Colors.Black };
            return new(shape,paint) { BackMaterial=paint };
        }
        var scene=new Scene(squareSnapshot:true);
        var face=Card(1.45,0,Brushes.Blue);
        var hand=Card(.57,forward?.55:-.55,Brushes.Red);
        var group=new Model3DGroup();
        group.Children.Add(reverse?hand:face);
        group.Children.Add(reverse?face:hand);
        group.Freeze();
        scene.Children.Add(new ModelVisual3D { Content=group });
        return Pixels(scene);
    }

    static Frame Pixels(Scene scene,int side=Side)
    {
        scene.Measure(new Size(side,side));
        scene.Arrange(new Rect(0,0,side,side));
        scene.UpdateLayout();
        var target=new RenderTargetBitmap(side,side,96,96,PixelFormats.Pbgra32);
        target.Render(scene);
        byte[] data=new byte[side*side*4];
        target.CopyPixels(data,side*4,0);
        // Share immutable pixels with the window, never its render target.
        var bitmap=BitmapSource.Create(side,side,96,96,PixelFormats.Pbgra32,null,data,side*4);
        bitmap.Freeze();
        int count=0,white=0,color=0;
        for(int i=0;i<data.Length;i+=4)
        {
            if(data[i+3]<245) continue;
            count++;
            int r=data[i+2],g=data[i+1],b=data[i];
            int lo=Math.Min(r,Math.Min(g,b)),hi=Math.Max(r,Math.Max(g,b));
            if(lo>=245) white++;
            if(hi-lo>=28) color++;
        }
        return new(bitmap,data,count,white,color);
    }

    // Keep the WPF synchronous 3D channel away from the live window
    // compositor, the selector event and unrelated UI snapshots. Only frozen
    // bitmaps and numeric statistics leave this single, serial render thread.
    sealed class PreviewWorker : IDisposable
    {
        readonly TaskCompletionSource<Dispatcher> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public PreviewWorker()
        {
            var thread=new Thread(()=>
            {
                try
                {
                    ready.TrySetResult(Dispatcher.CurrentDispatcher);
                    Dispatcher.Run();
                }
                catch(Exception e) { ready.TrySetException(e); }
            }) { IsBackground=true, Name="Yuzu · 角色预览" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        public async Task<(Frame,Frame)> Draw(AvatarCheck reference,AvatarCheck other,Rig rig,CancellationToken token)
        {
            var queue=await ready.Task;
            token.ThrowIfCancellationRequested();
            return await queue.InvokeAsync(()=>
            {
                token.ThrowIfCancellationRequested();
                var a=reference.Render(rig);
                token.ThrowIfCancellationRequested();
                var b=other.Render(rig);
                return (a,b);
            },DispatcherPriority.Normal,token);
        }
        public void Dispose()
        {
            _=ready.Task.ContinueWith(t=>t.Result.BeginInvokeShutdown(DispatcherPriority.Send),
                CancellationToken.None,TaskContinuationOptions.OnlyOnRanToCompletion,TaskScheduler.Default);
        }
    }

    internal static (Window Dialog,ComboBox Choice) Compare(string path,
        Action<int,Frame,Frame>? inspect=null)
    {
        var mint=new AvatarCheck(Runtime.DefaultModel);
        var selected=new AvatarCheck(path);
        var card=new Window { Title="Yuzu · 检查角色",Width=820,Height=615,
            MaxWidth=SystemParameters.WorkArea.Width,MaxHeight=SystemParameters.WorkArea.Height,
            WindowStartupLocation=WindowStartupLocation.CenterScreen,FontFamily=new FontFamily("Microsoft YaHei UI"),
            FontSize=14 };
        var root=new StackPanel { Margin=new Thickness(22) };
        var compare=new Grid { Height=Math.Clamp(SystemParameters.WorkArea.Height-290,200,354) };
        compare.ColumnDefinitions.Add(new()); compare.ColumnDefinitions.Add(new());
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new()); grid.ColumnDefinitions.Add(new());
        var cache=new Dictionary<int,(Frame,Frame)>();
        PreviewWorker? worker=null;
        CancellationTokenSource? request=null;
        bool closed=false;
        var status=new TextBlock { VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,5,0,0),
            TextWrapping=TextWrapping.Wrap };
        var recent=new Queue<int>();
        var options=new ComboBox { ItemsSource=new[] {
                "自然睁眼","角色左眼闭合","角色右眼闭合","双眼闭合","抬起角色左手","低头并闭眼","手掌移到脸前","手掌托住下巴",
                "轻轻张嘴","伸舌","舌尖向角色左侧","舌尖向角色右侧","舌尖向上","舌尖向下","摊开手掌","翻向手背","握拳","伸出食指"
            },
            SelectedIndex=0,Margin=new Thickness(0,12,0,5),MinWidth=195,HorizontalAlignment=HorizontalAlignment.Left };
        var images=new[]{new Image(),new Image()};
        var labels=new[]{new TextBlock(),new TextBlock()};
        for(int i=0;i<2;i++)
        {
            Grid.SetColumn(images[i],i); Grid.SetColumn(labels[i],i);
            compare.Children.Add(images[i]); grid.Children.Add(labels[i]);
            labels[i].TextWrapping=TextWrapping.Wrap;
        }
        async void Paint()
        {
            if(closed || !card.IsLoaded) return;
            request?.Cancel();
            using var current=request=new CancellationTokenSource();
            var rig=options.SelectedIndex switch {
                1=>Rig.Neutral with { RightEye=1 },
                2=>Rig.Neutral with { LeftEye=1 },
                3=>Rig.Neutral with { RightEye=1,LeftEye=1 },
                4=>Rig.Neutral with { Right=new(.06f,85,165,.1f) },
                5=>Rig.Neutral with { Pitch=17,RightEye=1,LeftEye=1 },
                6=>DemoMotion.Hand(.025f,.46f,1),
                7=>DemoMotion.Hand(.06f,-.37f,.48f,1),
                8=>Rig.Neutral with { Jaw=.14f },
                9=>Rig.Neutral with { Jaw=.34f,Tongue=new(.94f,0,0) },
                10=>Rig.Neutral with { Jaw=.34f,Tongue=new(.94f,.72f,0) },
                11=>Rig.Neutral with { Jaw=.34f,Tongue=new(.94f,-.72f,0) },
                12=>Rig.Neutral with { Jaw=.34f,Tongue=new(.94f,0,.72f) },
                13=>Rig.Neutral with { Jaw=.34f,Tongue=new(.94f,0,-.72f) },
                14=>DemoMotion.At(13.65f),
                15=>DemoMotion.At(15),
                16=>DemoMotion.At(16.7f),
                17=>DemoMotion.At(18),
                _=>Rig.Neutral
            };
            int pose=options.SelectedIndex;
            try
            {
                if(pose<0) return;
                if(!cache.TryGetValue(pose,out var frames))
                {
                    status.Text="正在生成预览…";
                    frames=await (worker??=new()).Draw(mint,selected,rig,current.Token);
                    if(closed || current.IsCancellationRequested || request!=current) return;
                    cache[pose]=frames;
                    recent.Enqueue(pose);
                    if(recent.Count>8) cache.Remove(recent.Dequeue());
                }
                var (test,sample)=frames;
                images[0].Source=test.Bitmap; images[1].Source=sample.Bitmap;
                labels[0].Text=$"Mint\n{test.Summary}";
                labels[1].Text=$"{Path.GetFileName(path)}\n{sample.Summary}";
                status.Text="";
                inspect?.Invoke(pose,test,sample);
            }
            catch(OperationCanceledException) when(closed || current.IsCancellationRequested) { }
            catch(Exception e)
            {
                if(!closed && request==current)
                {
                    images[0].Source=images[1].Source=null;
                    labels[0].Text=labels[1].Text="";
                    status.Text=Runtime.AvatarIssue(e);
                }
            }
            finally { if(request==current) request=null; }
        }
        options.SelectionChanged+=(_,_)=>Paint();
        root.Children.Add(new TextBlock { Text="对比角色",FontSize=23,FontWeight=FontWeights.SemiBold });
        root.Children.Add(new TextBlock { Text="选择动作，对比两个角色的表现。舌头和手指动作需要角色有相应的表情和骨骼。",TextWrapping=TextWrapping.Wrap });
        var navigation=new DockPanel();
        navigation.Children.Add(options);
        navigation.Children.Add(status);
        root.Children.Add(navigation); root.Children.Add(compare); root.Children.Add(grid);
        var scroll=new ScrollViewer { Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        scroll.SetResourceReference(Control.BackgroundProperty,"SolidBackgroundFillColorBaseBrush");
        card.Content=scroll;
        card.Loaded+=(_,_)=>Paint();
        card.Closed+=(_,_)=>
        {
            closed=true;
            request?.Cancel();
            worker?.Dispose();
            cache.Clear();
        };
        return (card,options);
    }

    public static bool Show(string path)
    {
        try
        {
            Compare(path).Dialog.ShowDialog();
            return true;
        }
        catch(Exception ex)
        {
            MessageBox.Show(Runtime.AvatarIssue(ex),"Yuzu · 检查角色");
            return false;
        }
    }
}
