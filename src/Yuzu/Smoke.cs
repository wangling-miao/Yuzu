using System.Diagnostics;
using Drawing=System.Drawing;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using System.Windows.Media.Imaging;
using Yuzu.Tests;

namespace Yuzu;

public partial class App
{
    // Only enabled by the explicit --self-test entry point. Isolated settings,
    // generated input, no camera enumeration, recording or network requests.
    async Task RunSmokeAsync(string output,string weights)
    {
        static void Check(bool test,string reason)
        {
            if(!test) throw new InvalidOperationException(reason);
        }
        void Mark(string value)=>File.AppendAllText(Path.Combine(output,"smoke.txt"),"PASS "+value+"\n");
        async Task Until(Func<bool> ready,string step,int ms=20000)
        {
            var timer=Stopwatch.StartNew();
            while(!ready() && timer.ElapsedMilliseconds<ms) await Task.Delay(40);
            Check(ready(),step+" / "+wizard?.CurrentError+" / "+wizard?.CalibrationInfo.Text+" / "+wizard?.Tracking.Text+
                $" / {wizard?.FinalState.Text} / {wizard?.CalibrationState} bridges={wizard?.BridgeSteps} left={wizard?.LastPose.Left.Target.Weight:F2} right={wizard?.LastPose.Right.Target.Weight:F2} rightXY={wizard?.LastPose.Right.Target.Position}"+
                $" tongue score={runtime.Session?.Face?.Data.Tongue.Score:F4} applied={wizard?.LastPose.Tongue}");
        }
        static void Press(Button b)
        {
            Check(b.IsEnabled,"disabled button "+b.Content);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        static RenderTargetBitmap Snapshot(FrameworkElement source,string file,int dpi=96)
        {
            source.UpdateLayout();
            double scale=dpi/96.0;
            var frame=new RenderTargetBitmap((int)Math.Ceiling(source.ActualWidth*scale),(int)Math.Ceiling(source.ActualHeight*scale),
                                             dpi,dpi,PixelFormats.Pbgra32);
            frame.Render(source);
            var png=new PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame));
            using var dest=File.Create(file);
            png.Save(dest);
            return frame;
        }

        var updates=new SmokeRelease();
        updateClient=()=>new HttpClient(updates,false);
        bool acceptRelease=false;
        int prompts=0,openedPages=0;
        ReleaseResult? notice=null;
        Uri? openedRelease=null;
        updatePrompt=(r,_)=>{ prompts++; notice=r;return acceptRelease; };
        openUpdate=uri=>{ openedPages++; openedRelease=uri; };

        // The atlas is generated in the private test directory, not bundled.
        // Read actual WPF pixels so that white silhouettes and swapped axes
        // are distinguishable from a successful asset parse.
        var atlasPath=Path.Combine(weights,"atlas.glb");
        var control=new AvatarCheck(atlasPath,true).Render(Rig.Neutral);
        var quadrantTest=new AvatarCheck(atlasPath);
        var actual=quadrantTest.Render(Rig.Neutral);
        var wink=quadrantTest.Render(Rig.Neutral with { RightEye=1 });
        bool quadrant=actual.Quadrants(out var rgb);
        control.Quadrants(out var older);
        foreach(var (title,pixels) in new[]{("relative",control),("atlas",actual),("atlas-wink",wink)})
        {
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(pixels.Bitmap));
            using var file=File.Create(Path.Combine(output,title+".png"));
            encoder.Save(file);
        }
        string colors=$"relative {control.Detail} RGB={older}\nabsolute {actual.Detail} RGB={rgb} winkChanged={actual.Changed(wink)}";
        File.WriteAllText(Path.Combine(output,"atlas.txt"),colors);
        Check(quadrant && actual.Solid>10000 && actual.Colorful>actual.Solid*.94 &&
            actual.White<actual.Solid*.01 && actual.ZeroAlphaRgb==0 && actual.Pixels[3]==0 && actual.Changed(wink)>500,
            "unlit PNG atlas must be red/green/blue/yellow on transparent background "+colors);
        Mark("shared UV atlas WPF on transparent desktop: "+colors);
        var mintCheck=new AvatarCheck(Runtime.DefaultModel);
        var reference=mintCheck.Render(Rig.Neutral);
        Check(reference.Colorful>500 && reference.Changed(mintCheck.Render(Rig.Neutral with { LeftEye=1,RightEye=1 }))>8,
            "independent Mint color and eyelid reference");
        Mark("offline character comparison uses colored Mint and a full closure");

        void Evidence(AvatarCheck.Frame frame,string name)
        {
            var png=new PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(frame.Bitmap));
            using var dest=File.Create(Path.Combine(output,name+".png"));
            png.Save(dest);
        }
        List<string> depthFailures=[];
        foreach(bool forward in new[]{false,true})
        foreach(bool reverse in new[]{false,true})
        {
            var card=AvatarCheck.Depth(forward,reverse);
            string tag=$"z-{(forward?"front":"behind")}-{(reverse?"reverse":"normal")}";
            Evidence(card,tag);
            int width=card.Bitmap.PixelWidth;
            var b=card.Pixels;
            // Inspect both halves of the triangles, away from shared edges.
            // At width 4.55..5 the inner square covers +/-54px or more, the
            // outer square at least +/-139px. Test multiple points on each.
            int At(int x,int y)=>4*(width/2+x+width*(width/2+y));
            string Pixel(int i)=>$"{b[i+2]}/{b[i+1]}/{b[i]}/{b[i+3]}";
            // The WPF software Pbgra32 pass quantizes full coverage and
            // the corresponding full channel to either 254 or 255.
            bool Color(int i,bool red)=>b[i+3]>=254 && b[i+1]<=1 &&
                (red?b[i+2]>=254 && b[i]<=1:b[i]>=254 && b[i+2]<=1);
            int[] centre=[At(-15,7),At(0,0),At(14,-3)];
            int[] outer=[At(-96,-7),At(96,9),At(4,-96),At(-3,96)];
            string msg=$"{tag} center RGBA {string.Join(' ',centre.Select(Pixel))} "+
                $"backdrop {string.Join(' ',outer.Select(Pixel))} corner {Pixel(0)} {card.Detail}";
            if(centre.All(i=>Color(i,forward)) && outer.All(i=>Color(i,false)) && b[3]==0)
                Mark("WPF Z "+msg);
            else
            {
                File.AppendAllText(Path.Combine(output,"smoke.txt"),"FAIL WPF Z "+msg+"\n");
                depthFailures.Add(msg);
            }
        }
        foreach(var sampleName in new[]{"Mint","Orbit"})
        {
            var check=new AvatarCheck(Runtime.Bundled(sampleName));
            var rest=check.Render(Rig.Neutral);
            var smallRest=check.Render(Rig.Neutral,pixels:200);
            var smallJaw=check.Render(Rig.Neutral with { Jaw=.14f },pixels:200);
            Evidence(smallRest,sampleName+"-rest-200");
            Evidence(smallJaw,sampleName+"-soft-open-200");
            int changed=smallRest.Changed(smallJaw);
            Check(changed>=5,sampleName+" low jaw response at 200px");
            Mark($"{sampleName} 200px WPF neutral to 14% mouth changed {changed} pixels");
            // Reproduce the upward bend at the measured partial extension
            // where a flat target used to disappear in a front projection.
            var smallUp=check.Render(Rig.Neutral with { Jaw=.14f,Tongue=new(.57f,0,.43f) },pixels:200);
            var smallDown=check.Render(Rig.Neutral with { Jaw=.14f,Tongue=new(.74f,0,-.63f) },pixels:200);
            Evidence(smallUp,sampleName+"-tongue-up-200");
            Evidence(smallDown,sampleName+"-tongue-down-200");
            double TongueY(AvatarCheck.Frame frame)
            {
                int count=0,sum=0;
                var basis=smallJaw.Pixels;
                var pixels=frame.Pixels;
                for(int p=0;p<pixels.Length;p+=4)
                {
                    if(Math.Abs(pixels[p]-basis[p])+Math.Abs(pixels[p+1]-basis[p+1])+
                       Math.Abs(pixels[p+2]-basis[p+2])<=36) continue;
                    sum+=p/(4*200);
                    count++;
                }
                Check(count>=6,sampleName+" partial extension has a visible surface");
                return (double)sum/count;
            }
            double height=TongueY(smallDown)-TongueY(smallUp);
            Check(height>2,sampleName+" vertical projection");
            Mark($"{sampleName} 200px WPF tongue up/down changed {smallJaw.Changed(smallUp)}/{smallJaw.Changed(smallDown)} pixels, vertical travel {height:F2} pixels");
            var tongueLeft=check.Render(Rig.Neutral with { Jaw=.34f,Tongue=new(.94f,.72f,0) });
            var tongueRight=check.Render(Rig.Neutral with { Jaw=.34f,Tongue=new(.94f,-.72f,0) });
            Check(tongueLeft.Changed(tongueRight)>12,sampleName+" independent tongue direction");
            Evidence(tongueLeft,sampleName+"-tongue-left");
            var palmFrame=check.Render(DemoMotion.At(13.65f));
            var dorsalFrame=check.Render(DemoMotion.At(15));
            var fistFrame=check.Render(DemoMotion.At(16.7f));
            Check(palmFrame.Changed(dorsalFrame)>40 && palmFrame.Changed(fistFrame)>40,sampleName+" hand silhouettes");
            Evidence(palmFrame,sampleName+"-palm");
            Evidence(dorsalFrame,sampleName+"-dorsal");
            Evidence(fistFrame,sampleName+"-fist");
            // Fixed 480px camera, independent eye regions. A change in
            // geometry or total silhouette alone cannot prove a closed eye.
            var closed=check.Render(Rig.Neutral with { LeftEye=1,RightEye=1 });
            Evidence(closed,sampleName+"-closed");
            foreach(int cx in new[]{198,282})
            {
                (int Color,int Ink) EyeInk(AvatarCheck.Frame frame)
                {
                    int color=0,ink=0;
                    for(int y=204;y<259;y++)
                    for(int x=cx-24;x<cx+24;x++)
                    {
                        int i=4*(x+frame.Bitmap.PixelWidth*y);
                        var p=frame.Pixels;
                        if(p[i+3]<240) continue;
                        int red=p[i+2],green=p[i+1],blue=p[i];
                        if(green>red+34 && green>=108 && blue>=85) color++;
                        if(red<105 && red>green+12 && green<80) ink++;
                    }
                    return (color,ink);
                }
                var opened=EyeInk(rest);
                var shut=EyeInk(closed);
                string line=$"{sampleName} eye at {cx} colored pixels {opened.Color} -> {shut.Color}, closed ink={shut.Ink}";
                Check(sampleName=="Mint"?opened.Color>120 && shut.Color==0 && shut.Ink>48:
                    opened.Color>450 && shut.Color>24 && shut.Color<opened.Color*.20f,line);
                Mark(line);
            }
            var front=DemoMotion.Hand(.025f,.46f,1);
            var cup=DemoMotion.Hand(.06f,-.37f,.48f,1);
            var forward=check.Render(front);
            var contact=check.Render(cup);
            var marker=check.Render(front,true);
            var underside=check.Render(cup,true);
            var head=check.Render(Rig.Neutral,markHead:true);
            Evidence(underside,sampleName+"-chin-pass");
            Evidence(head,sampleName+"-head-pass");
            Evidence(forward,sampleName+"-cover");
            Evidence(contact,sampleName+"-chin");
            Evidence(marker,sampleName+"-hand-pass");
            // Front-of-face coverage within the neutral lower face. Exclude
            // sleeves, background and torso using a separate hand material ID.
            int Count(AvatarCheck.Frame hand)
            {
                int hits=0;
                for(int y=202;y<282;y++)
                for(int x=166;x<314;x++)
                {
                    int at=4*(x+hand.Bitmap.PixelWidth*y);
                    var p=hand.Pixels;
                    if(rest.Pixels[at+3]>245 && p[at]>195 && p[at+1]<45 && p[at+2]>195) hits++;
                }
                return hits;
            }
            bool Marked(AvatarCheck.Frame frame,int x,int y)
            {
                int k=4*(x+frame.Bitmap.PixelWidth*y);
                var b=frame.Pixels;
                return b[k+3]>245 && b[k]>195 && b[k+1]<45 && b[k+2]>195;
            }
            // Compare the actual visible jaw against the hand in the support
            // pose. Testing the skeleton alone missed the collar occlusion.
            int gap=480,closeColumns=0;
            for(int x=186;x<294;x++)
            {
                int lowest=-1,highest=480;
                for(int y=252;y<404;y++)
                {
                    if(Marked(head,x,y)) lowest=y;
                    if(Marked(underside,x,y)) highest=Math.Min(highest,y);
                }
                if(lowest<0 || highest>=480) continue;
                int separation=highest-lowest-1;
                gap=Math.Min(gap,separation);
                if(separation is >=-1 and <=12) closeColumns++;
            }
            int covered=Count(marker),below=Count(underside);
            string msg=$"WPF {sampleName} marked hand in central face rectangle cover={covered} chin={below} changed={forward.Changed(contact)} jawGap={gap}px closeColumns={closeColumns}";
            if(covered>270 && below<covered*.12 && forward.Changed(contact)>550 &&
               gap is >=-1 and <=9 && closeColumns>=4) Mark(msg);
            else
            {
                File.AppendAllText(Path.Combine(output,"smoke.txt"),"FAIL "+msg+"\n");
                depthFailures.Add(msg);
            }
        }

        // Real Windows bitmap conversion and buffer ownership, without
        // opening a sensor. Exercise both BGRA and a native gray format.
        using(var sample=Synthetic.Draw())
        using(var bitmap=SoftwareBitmap.CreateCopyFromBuffer(sample.Bytes.AsBuffer(0,sample.ByteCount),
            BitmapPixelFormat.Bgra8,sample.Width,sample.Height,BitmapAlphaMode.Ignore))
        using(var color=Camera.Copy(bitmap,37))
        using(var gray=SoftwareBitmap.Convert(bitmap,BitmapPixelFormat.Gray8))
        using(var converted=Camera.Copy(gray,99))
        {
            Check(color.Time==37 && color.Bytes.AsSpan(0,color.ByteCount).SequenceEqual(sample.Bytes.AsSpan(0,sample.ByteCount)),
                "WinRT BGRA buffer mismatch");
            Check(converted.Width==640 && converted.Height==480 && converted.Time==99 &&
                converted.Bytes[0]>100 && converted.Bytes[0]==converted.Bytes[2],"WinRT format conversion");
        }
        Mark("Windows SoftwareBitmap BGRA and Gray8 to camera frame (generated data)");
        int opens=0,releases=0,stimulus=0;
        string? activeCamera=null;
        bool available=false,occupied=false;
        runtime.Cameras=()=>Task.FromResult(available ? new[]{new CameraInfo("one","Synthetic A · 合成输入"),
            new CameraInfo("two","Synthetic B · 合成输入")} : Array.Empty<CameraInfo>());
        runtime.CameraFactory=()=>new SyntheticCamera(id=>{activeCamera=id;opens++;},()=>releases++,occupied,()=>Volatile.Read(ref stimulus));
        await StartForUserAsync(false);
        await Until(()=>wizard?.IsLoaded==true,"setup launch");
        var w=wizard!;
        Check(!runtime.Prefs.Complete && w.CurrentStep==0 && runtime.Session==null && opens==0,"privacy gate");
        RenderTargetBitmap Page(string name)
        {
            var view=(FrameworkElement)w.Content;
            view.UpdateLayout();
            var point=w.Next.TranslatePoint(new Point(w.Next.ActualWidth,w.Next.ActualHeight),view);
            Check(point.X<=view.ActualWidth && point.Y<=view.ActualHeight,"navigation clipped on "+name);
            return Snapshot(view,Path.Combine(output,name+".png"));
        }
        void CheckDetailRows(RenderTargetBitmap image,TextBlock label,int lines)
        {
            // Read from the actual whole-page PNG buffer. A child can have a
            // valid layout rectangle while its parent is still clipping it.
            var origin=label.TranslatePoint(new Point(0,0),(FrameworkElement)w.Content);
            var pitch=(int)Math.Round(label.LineHeight);
            var width=Math.Min((int)label.ActualWidth,240);
            var top=(int)Math.Round(origin.Y);
            var x=(int)Math.Round(origin.X);
            Check(label.IsVisible && label.Text.Split('\n').Length==lines && width>=140 && pitch>12 &&
                x>=0 && top>=0 && x+width<=image.PixelWidth && top+pitch*lines<=image.PixelHeight,"bounds for "+label.Name);
            var hits=new List<int>();
            for(int row=0;row<lines;row++)
            {
                var rect=new Int32Rect(x,top+row*pitch+2,width,pitch-4);
                var buffer=new byte[rect.Width*rect.Height*4];
                image.CopyPixels(rect,buffer,rect.Width*4,0);
                // Both themes have a uniform panel background. Contrast
                // against its median also ignores a thin divider at the edge.
                var values=new int[buffer.Length/4];
                for(int j=0;j<values.Length;j++) values[j]=(buffer[j*4]+2*buffer[j*4+1]+buffer[j*4+2])/4;
                Array.Sort(values);
                int baseline=values[values.Length/2];
                int ink=values.Count(v=>Math.Abs(v-baseline)>68);
                Check(ink>=95,$"clipped {label.Name} row {row+1} pixels={ink}");
                hits.Add(ink);
            }
            Mark($"{label.Name} visible pixels per line {string.Join('/',hits)}");
        }
        Page("setup");
        Mark("first launch wizard, privacy gate and packaged asset");
        // Exercise constrained work areas and high-density render targets.
        // The runner's actual monitor DPI and the user's display are untouched.
        double savedWidth=w.Width,savedHeight=w.Height;
        w.Width=w.MinWidth;
        w.Height=w.MinHeight;
        await Task.Delay(160);
        var visual=(FrameworkElement)w.Content;
        foreach(int dpi in new[]{144,192})
        {
            var frame=Snapshot(visual,Path.Combine(output,$"compact-{dpi}dpi.png"),dpi);
            Check(frame.PixelWidth>=visual.ActualWidth*dpi/96 && frame.PixelHeight>=visual.ActualHeight*dpi/96,"render target resolution");
            var corner=w.Next.TranslatePoint(new Point(w.Next.ActualWidth,w.Next.ActualHeight),visual);
            var demoCorner=w.TryDemo.TranslatePoint(new Point(w.TryDemo.ActualWidth,w.TryDemo.ActualHeight),visual);
            Check(corner.Y<=visual.ActualHeight && corner.X<=visual.ActualWidth && demoCorner.X<corner.X-w.Next.ActualWidth,
                "compact wizard navigation should remain visible");
        }
        w.Width=savedWidth;
        w.Height=savedHeight;
        await Task.Delay(160);
        Mark("minimum-size navigation and 144/192 dpi WPF render targets (no physical DPI changes)");
        var info=new ExampleInfo { Owner=w };
        info.Show();
        await Until(()=>info.IsLoaded,"sample details");
        Check(info.AppLegal.Text.Contains("GNU AFFERO GENERAL PUBLIC LICENSE") && info.AppLegal.Text.Length>33000,
            "application AGPL notice");
        Check(info.Legal.Text.Contains("CC0 1.0 Universal") && info.Legal.Text.Length>6000,"sample legal text");
        Snapshot((FrameworkElement)info.Content,Path.Combine(output,"examples.png"));
        info.Close();
        Mark("original sample details, two rendered cards and bundled CC0 text");
#pragma warning disable WPF0001
        ThemeMode=System.Windows.ThemeMode.Dark;
        await Task.Delay(160);
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"dark.png"));
        ThemeMode=System.Windows.ThemeMode.System;
        await Task.Delay(180);
        w.UpdateLayout();
#pragma warning restore WPF0001
        string imported=Path.Combine(runtime.DataPath,"外部 演示.glb");
        File.Copy(Runtime.Bundled("Orbit"),imported);
        AvatarCheck.Frame? mintBase=null,orbitBase=null;
        var compared=new HashSet<int>();
        AvatarCheck.Frame? tongueMint=null,tongueOrbit=null,palmMint=null,palmOrbit=null;
        void InspectPose(int index,AvatarCheck.Frame mint,AvatarCheck.Frame orbit)
        {
            if(index==0 && mintBase==null) { mintBase=mint;orbitBase=orbit; }
            int first=mintBase!.Changed(mint),second=orbitBase!.Changed(orbit);
            if(compared.Add(index) && index is 0 or 1 or 2 or 3)
            {
                Evidence(mint,"check-Mint-"+index);
                Evidence(orbit,"check-Orbit-"+index);
            }
            if(index==9) { tongueMint=mint;tongueOrbit=orbit; }
            if(index==14) { palmMint=mint;palmOrbit=orbit; }
            var note=$"offline pose {index}, changed pixels Mint={first}/{mintBase.Solid} ({mint.Detail}) Orbit={second}/{orbitBase.Solid} ({orbit.Detail})";
            bool ok=mint.Solid>1000 && orbit.Solid>1000 && mint.Colorful>500 && orbit.Colorful>500 &&
                mint.ZeroAlphaRgb==0 && orbit.ZeroAlphaRgb==0;
            // A red cast or stripes can still change only the expected eye.
            // Require the scarf and teal or gold surfaces in both fixtures.
            int Swatches(AvatarCheck.Frame frame,bool teal)
            {
                int count=0;
                var p=frame.Pixels;
                for(int i=0;i<p.Length;i+=4)
                    if(p[i+3]>=245 && (teal?p[i+1]>130 && p[i+1]>p[i+2]+55 && p[i]>95:
                        p[i+2]>185 && p[i+1]>120 && p[i+1]>p[i]+65)) count++;
                return count;
            }
            ok&=Swatches(mint,true)>300 && Swatches(orbit,false)>300;
            if(index==0) ok&=first==0 && second==0;
            if(index is >=1 and <=3)
                ok&=first>8 && second>8 && first<mintBase.Solid*.2 && second<orbitBase.Solid*.2;
            if(index is >=10 and <=13)
                ok&=tongueMint!.Changed(mint)>3 && tongueOrbit!.Changed(orbit)>3;
            if(index is >=15 and <=17)
                ok&=palmMint!.Changed(mint)>40 && palmOrbit!.Changed(orbit)>40;
            if(ok) Mark(note);
            else
            {
                File.AppendAllText(Path.Combine(output,"smoke.txt"),"FAIL "+note+"\n");
                depthFailures.Add(note);
            }
        }
        var (compare,action,previewA,previewB)=AvatarCheck.Compare(imported);
        compare.Show();
        await Until(()=>compare.IsLoaded && compare.IsVisible,"offline role comparison");
        async Task CapturePose(int move,string file)
        {
            action.SelectedIndex=move;
            await Task.Delay(240);
            var (a,b)=ComparisonPixels.Capture(compare,previewA,previewB,Path.Combine(output,file+".png"));
            InspectPose(move,a,b);
        }
        foreach(int move in Enumerable.Range(0,18)) await CapturePose(move,"compare-"+move);
        for(int repeat=0;repeat<3;repeat++)
        foreach(int index in new[]{14,17,0,3,4,5,7,6,2,1,12}) action.SelectedIndex=index;
        await CapturePose(1,"compare-wink-again");
        await CapturePose(0,"compare-neutral-again");
        action.SelectedIndex=13;
        compare.Close();
        Check(runtime.Session==null && opens==0,"offline comparison must leave the camera closed");
        Check(compared.Count==18,"missing offline character poses");
        Mark("offline comparison dialog, two characters, all 18 poses, no camera");
        w.PickAvatar=()=>imported;
        Press(w.ChooseAvatar);
        Check(w.StageCaption.Text=="外部 演示" && w.CharacterBox.SelectedIndex==2 && w.CharacterDetail.Text.Contains("圆唇"),
            "imported GLB from Unicode path");
        string invalid=Path.Combine(runtime.DataPath,"invalid.glb");
        File.WriteAllBytes(invalid,[0,0,0,0]);
        w.PickAvatar=()=>invalid;
        Press(w.ChooseAvatar);
        Check(w.StageCaption.Text=="外部 演示" && w.CurrentError.Contains("保留原角色"),"broken GLB changed selection");
        // WPF applies the expander's template after its collapsed parent
        // becomes visible. Check both the actual actions and the content
        // after the corresponding layout and dispatcher pass.
        await Task.Delay(180);
        Page("invalid-role");
        string errorLayout=$"feedback={w.Feedback.IsVisible}, panel={w.ErrorPanel.Visibility}/{w.ErrorPanel.IsVisible}, "+
            $"width={w.ErrorPanel.ActualWidth}, expanded={w.ErrorPanel.IsExpanded}, chars={w.ErrorDetail.Text.Length}";
        Check(w.ErrorPanel.IsVisible && w.ErrorPanel.ActualWidth>0 && w.ErrorDetail.Text.Length>0 &&
            !w.ErrorPanel.IsExpanded,"import error details "+errorLayout);
        w.ErrorPanel.IsExpanded=true;
        await Task.Delay(180);
        Page("invalid-role-detail");
        await Until(()=>w.ErrorDetail.IsVisible && w.ErrorDetail.ActualWidth>0,"open import details");
        w.ErrorPanel.IsExpanded=false;
        w.CharacterBox.SelectedIndex=0;
        Check(w.StageCaption.Text=="Mint" && w.CurrentError.Length==0,"switch to sample");
        Mark("import via wizard with injected file picker, invalid file preserves current GLB, switch back to sample");
        Press(w.TryDemo);
        await Until(()=>pet?.ShowingDemo==true && wizard==null,"first-run offline preview");
        Check(opens==0 && runtime.Session==null && !runtime.Prefs.Usable && !File.Exists(Path.Combine(runtime.DataPath,"settings.json")),
            "demo must not complete setup");
        await ConfigureAsync();
        await Until(()=>wizard?.IsLoaded==true,"return from offline preview to setup");
        w=wizard!;
        Check(w.CurrentStep==0 && opens==0,"offline preview consent was bypassed");
        w.PreviewLabel.Text="合成自测 · 未用摄像头";
        Mark("welcome offline demo and return to setup without camera access or completed settings");
        Press(w.Next);
        await Until(()=>!w.Busy && w.CurrentStep==1,"device check");
        Check(!w.Next.IsEnabled && runtime.Session==null,"absent camera should not pass");
        Page("camera-missing");
        Mark("no camera blocked");
        var listCameras=runtime.Cameras;
        runtime.Cameras=()=>Task.FromException<CameraInfo[]>(new UnauthorizedAccessException());
        Press(w.Refresh);
        await Until(()=>!w.Busy,"privacy gate");
        Check(!w.Next.IsEnabled && w.CameraResult.Text.Contains("权限") && opens==0,"denied camera permission");
        Page("camera-denied");
        Mark("permission denied before opening a synthetic sensor");
        runtime.Cameras=listCameras;
        available=true; occupied=true;
        Press(w.Refresh);
        await Until(()=>!w.Busy,"busy check");
        Check(!w.Next.IsEnabled && runtime.Session==null && w.CameraResult.Text.Contains("占用"),"camera busy");
        Page("camera-busy");
        Mark("busy camera blocked, failure explained");
        occupied=false;
        Press(w.Refresh);
        await Until(()=>!w.Busy && w.Next.IsEnabled,"preview: "+w.RuntimeInfo.Text);
        Check(opens==2 && releases==1 && activeCamera=="one","preview cleanup");
        w.CameraBox.SelectedIndex=1;
        await Until(()=>!w.Busy && w.Next.IsEnabled && activeCamera=="two" && w.Preview.Source!=null,"switch preview");
        Check(opens==3 && releases==2,"previous camera was not released");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"camera.png"));
        w.SystemDetails.IsExpanded=true;
        await Task.Delay(450);
        Page("device-details");
        w.SystemDetails.IsExpanded=false;
        Mark("switch to second synthetic camera, old stream released before the new preview");
        Press(w.Next);
        await Until(()=>!w.Busy && w.CurrentStep==2,"installer");
        Check(runtime.Session==null && !w.Next.IsEnabled && !w.Accept.IsChecked.GetValueOrDefault(),"no model, no consent");
        Check(w.TrackingChoice.SelectedIndex==(int)TrackingMode.Wrist,"new users can start in wrist mode");
        Check(!w.Fetch.IsEnabled && !w.Offline.IsEnabled,"license gate");
        Page("models");
        w.TrackingChoice.SelectedIndex=(int)TrackingMode.Face;
        await Task.Delay(160);
        await Until(()=>!w.Busy && w.Next.IsEnabled && !w.Accept.IsVisible && !w.Fetch.IsVisible,"face without external weights");
        Page("face-only-models");
        Press(w.Next);
        await Until(()=>!w.Busy && w.CurrentStep==3 && w.Next.IsEnabled,"local face only",45000);
        Check(runtime.Session!.FaceState.Ready && !runtime.Session.PoseState.Ready &&
            !runtime.Session.PalmState.Ready && runtime.Session.Pose==null,"only face loaded");
        Press(w.Next);
        await Until(()=>w.CurrentStep==4 && w.FinalState.Text.Contains("只跟踪脸"),"face only calibration");
        Page("face-only");
        Press(w.Previous);
        await Until(()=>!w.Busy && w.CurrentStep==3,"leave face calibration");
        w.LiveChoice.SelectedIndex=(int)TrackingMode.Full;
        await Until(()=>!w.Busy && w.CurrentStep==2 && !w.Next.IsEnabled && w.Accept.IsVisible,"full requires consent");
        Check(runtime.Session==null && !w.Accept.IsChecked.GetValueOrDefault(),"mode switch must not bypass license");
        Mark("face-only starts and calibrates without downloading pose or starting arms, consent required on switch");
        w.Accept.IsChecked=true;
        w.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Press(w.Fetch);
        await Until(()=>!w.Busy,"offline network");
        Check(!w.Next.IsEnabled && w.CurrentError.Contains("下载失败") && w.Fetch.IsEnabled,"HTTP failure and retry");
        Page("download-error");
        Press(w.Fetch);
        await Until(()=>!w.Busy,"bad checksum");
        Check(!w.Next.IsEnabled && w.CurrentError.Contains("校验失败") && !w.CurrentError.Contains("SHA-256") && w.ErrorDetail.Text.Contains("SHA-256") && w.Offline.IsEnabled,"digest failure and local repair");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"checksum-error.png"));
        w.SelectPackage=name=>Path.Combine(weights,name);
        Press(w.Offline);
        await Until(()=>!w.Busy && w.Next.IsEnabled,"import verified local model");
        Mark("license opt-in, simulated HTTP failure, retry, bad SHA rejected, local repair via installer UI");
        Press(w.Previous);
        await Until(()=>w.CurrentStep==1 && !w.Busy && w.Next.IsEnabled,"back");
        Press(w.Next);
        await Until(()=>w.CurrentStep==2 && !w.Busy && w.Next.IsEnabled,"verified models");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"devices.png"));
        Mark("verified packaged face and offline pose import, camera re-open");
        if(!NativeProcessor.Probe().Contains("\nNPU",StringComparison.Ordinal))
        {
            Check(!w.FaceDevice.Items.Contains(Backend.NPU) && !w.HandDevice.Items.Contains(Backend.NPU),
                "unavailable NPU hidden from fresh choices");
            // Restore an explicit preference saved on a different machine.
            DeviceUi.BackendBox(w.FaceDevice,Backend.NPU,available:runtime.Available);
            Press(w.Next);
            await Until(()=>!w.Busy,"NPU failure",45000);
            Check(w.CurrentStep==2 && w.BackendInfo.Text.Contains("NPU") && runtime.Session==null,
                "missing NPU must not fall back to CPU");
            Check(w.UseCpu.IsVisible && w.FaceDevice.SelectedItem is Backend.NPU && w.BodyDevice.SelectedItem is Backend.Auto &&
                w.HandDevice.SelectedItem is Backend.Auto,
                "device choice must be preserved until user retries");
            Page("npu-missing");
            var cpuBottom=w.UseCpu.TranslatePoint(new Point(0,w.UseCpu.ActualHeight),w);
            Check(w.UseCpu.IsEnabled && cpuBottom.Y<w.ActualHeight && cpuBottom.Y>0,"CPU retry visible without scrolling");
            Press(w.UseCpu);
            Mark("absent NPU refused by UI, explicitly selected CPU for retry");
        }
        else Press(w.Next);
        await Until(()=>!w.Busy,"compile models",60000);
        Check(w.CurrentStep==3,w.CurrentError+" / "+w.BackendInfo.Text);
        Check(runtime.Session!.FaceState.Actual.StartsWith("CPU") && runtime.Session.PoseState.Actual.StartsWith("CPU"),"CPU execution");
        Check(w.MotionMirror.IsChecked==true && w.PreviewMirror.IsChecked==true,"fresh profile mirrors");
        Press(w.Next);
        await Until(()=>!w.Busy && w.CalibrationInfo.Text.Contains("手腕跟随"),"missing wrists must block full calibration");
        Check(!w.Calibrated && !w.Next.IsEnabled && !w.Tracking.Text.Contains("手臂已校准"),"premature arm success");
        Page("framing");
        w.LiveChoice.SelectedIndex=(int)TrackingMode.Raise;
        await Until(()=>!w.Busy && w.Next.IsEnabled && runtime.Session?.PalmState.Ready==true && w.Tracking.Text.Contains("校准时请放下手") && !w.Tracking.Text.Contains("把手抬到镜头里"),
            "near mode",45000);
        Check(runtime.Session!.PalmState.Actual.StartsWith("CPU") && runtime.Session.PalmState.Detail?.Device==Backend.CPU &&
            runtime.Session.FaceState.Detail?.Ready==true && !w.Tracking.Text.Contains("上半身已跟踪"),"hand and tongue devices separate");
        Page("raise");
        Mark("full calibration rejects cropped wrists, explicit close-up and palm CPU ready");
        var calibrationTimer=Stopwatch.StartNew();
        Press(w.Next);
        long lastMark=-1;
        bool Calibrated()
        {
            long now=Environment.TickCount64;
            if(lastMark<0 || now-lastMark>750)
            {
                lastMark=now;
                var s=runtime.Session;
                var f=s?.Face; var p=s?.Pose;
                File.AppendAllText(Path.Combine(output,"timing.txt"),
                    $"elapsed={calibrationTimer.ElapsedMilliseconds}ms {w.CalibrationState} sample={w.Samples.Value} face={f?.Milliseconds:F1}ms age={now-f?.Time} pose={p?.Milliseconds:F1}ms age={now-p?.Time} {w.CalibrationInfo.Text}\n");
            }
            return w.Calibrated && w.CurrentStep==4;
        }
        await Until(Calibrated,"calibration");
        Mark($"first calibration in {calibrationTimer.ElapsedMilliseconds} ms");
        await Until(()=>w.FinalState.Text.Contains("CPU") && w.MouthState.Text.Contains("张嘴") && w.MouthState.Text.Contains('%'),"live device and mouth indicators");
        await Until(()=>w.LastPose.Smile<.03f && w.LastPose.Lips.Max<.02f,"settled face after first calibration");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"tracking-cropped.png"));
        Mark("synthetic camera -> both actual OpenVINO CPU pipelines -> calibration");
        async Task Follow(int pattern,string label,Func<Rig,bool> matches)
        {
            Volatile.Write(ref stimulus,pattern);
            await Until(()=>matches(w.LastPose),"live "+label,7500);
            await Task.Delay(120);
            await Until(()=>matches(w.LastPose),"settled "+label,7500);
            var r=w.LastPose;
            Check(matches(r),"snapshot "+label);
            Snapshot(w.Stage,Path.Combine(output,"motion-"+label+".png"));
            if(label.StartsWith("wrist-",StringComparison.Ordinal))
                Mark($"{label} wrist X/Y/Z, cup, weight (screen R / screen L) "+
                    $"{r.Right.Target.Position.X:F2}/{r.Right.Target.Position.Y:F2}/{r.Right.Target.Forward:F2} {r.Right.Target.Cup:F2} {r.Right.Target.Weight:F2} | "+
                    $"{r.Left.Target.Position.X:F2}/{r.Left.Target.Position.Y:F2}/{r.Left.Target.Forward:F2} {r.Left.Target.Cup:F2} {r.Left.Target.Weight:F2}");
            Mark($"{label} screen left/right: shoulder={r.Left.Lift:F3}/{r.Right.Lift:F3} upper={r.Left.Upper:F1}/{r.Right.Upper:F1} blink={r.LeftEye:F2}/{r.RightEye:F2} jaw={r.Jaw:F2} funnel={r.Lips.Funnel:F2} pucker={r.Lips.Pucker:F2} stretch={r.Lips.Stretch:F2} close={r.Lips.Close:F2} tongue={r.Tongue.Out:F2}/{r.Tongue.Horizontal:F2}/{r.Tongue.Vertical:F2}");
        }
        await Follow(22,"soft-speech",r=>r.Jaw is >.07f and <.29f && r.Tongue.Out<.02f);
        await Follow(23,"tongue-screen-left",r=>r.Tongue.Horizontal<-.16f && r.Tongue.Out>.35f);
        await Follow(24,"tongue-screen-right",r=>r.Tongue.Horizontal>.16f && r.Tongue.Out>.35f);
        await Follow(25,"tongue-down",r=>r.Tongue.Vertical<-.36f && r.Tongue.Out>.45f);
        await Follow(26,"tongue-up",r=>r.Tongue.Vertical>.18f && r.Tongue.Out>.32f);
        await Follow(0,"rest-after-tongue",r=>r.Tongue.Out<.008f && r.Jaw<.02f);
        Mark("packaged CPU face path: quiet speech, both horizontal directions with action mirror, down, up and retraction");
        await Follow(1,"open",r=>r.Jaw>.58f && r.Tongue.Out<.02f);
        await Follow(2,"round",r=>r.Lips.Funnel>.48f);
        await Follow(3,"wide",r=>r.Lips.Stretch>.4f && r.Jaw<.14f);
        await Follow(4,"sealed",r=>r.Lips.Close>.15f && r.Jaw<.04f);
        await Follow(5,"purse",r=>r.Lips.Pucker>.6f);
        await Follow(6,"mirror-default",r=>r.Left.Upper< -50 && r.LeftEye>.30 && r.RightEye<.08);
        await Until(()=>w.FinalState.Text.Contains("左手已抬起"),"one near palm");
        Page("raise-left");
        w.FinalMirror.IsChecked=false;
        w.FinalMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Follow(6,"left",r=>r.Right.Upper>55 && r.RightEye>.3 && r.LeftEye<.08 && r.Lips.Max<.1);
        w.PreviewMirror.IsChecked=false;
        w.PreviewMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Task.Delay(280);
        Check(w.Flip.ScaleX==1 && w.LastPose.RightEye>.3 && w.LastPose.Right.Upper>55,"preview must not swap anatomy");
        w.MotionMirror.IsChecked=true;
        w.MotionMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Follow(6,"reflected",r=>r.Left.Upper< -55 && r.LeftEye>.3 && r.RightEye<.08);
        w.MotionMirror.IsChecked=false;
        w.MotionMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Follow(11,"both-close",r=>r.Left.Upper< -50 && r.Right.Upper>50);
        await Until(()=>w.FinalState.Text.Contains("双手已抬起"),"two near palms");
        await Follow(12,"lowered-close",r=>Math.Abs(r.Left.Upper+12)<.4 && Math.Abs(r.Right.Upper-12)<.4);
        Check(w.FinalState.Text.Contains("把手抬到镜头里"),"hands out of view must not claim success");
        Mark("real cropped CPU frames: single and both hands, lowering, independent mirror controls");
        await Follow(7,"absent",r=>runtime.Session?.Face?.Data.Seen==false && runtime.Session?.Pose?.Data.Seen==false &&
            r.LeftEye<.01 && r.RightEye<.01 && Math.Abs(r.Left.Upper+12)<.2 && r.Lips.Max<.01);
        await Follow(0,"neutral",r=>runtime.Session?.Face?.Data.Seen==true && runtime.Session?.Pose?.Data.Seen==true &&
            r.Lips.Max<.03 && r.Jaw<.03);
        Mark("live visual articulation, independent preview/action mirrors, neutral on loss and recovery");
        Press(w.Previous);
        await Until(()=>!w.Busy && w.CurrentStep==3 && w.Next.IsEnabled,"near wrist recalibration");
        w.LiveChoice.SelectedIndex=(int)TrackingMode.Wrist;
        await Until(()=>!w.Busy && w.Next.IsEnabled && runtime.Session?.PalmState.Ready==true &&
            w.Tracking.Text.Contains("手腕跟随"),"wrist pipeline",45000);
        Page("wrist-calibration");
        Press(w.Next);
        await Until(()=>w.CurrentStep==4 && w.FinalState.Text.Contains("把手抬到镜头里"),"wrist calibration");
        await Follow(14,"wrist-side",r=>r.Right.Target.Weight>.91f && r.Right.Target.Position.X>.77f && r.Left.Target.Weight<.05f);
        await Until(()=>w.FinalState.Text.Contains("左手跟随中"),"wrist feedback");
        // The generated wrist centres are at 130, 195 and 256 pixels, with
        // a chin near 237 and a 137px face. With refined joint 0 the middle
        // target is +.31, not the older palm detector's biased +.23.
        bool AtHeight(Rig r,int y)=>Math.Abs(r.Right.Target.Position.Y-(237-y)/137f)<.105f;
        await Follow(15,"wrist-up",r=>r.Right.Target.Weight>.89f && AtHeight(r,130));
        var high=w.LastPose.Right.Target.Position.Y;
        await Follow(16,"wrist-middle",r=>r.Right.Target.Weight>.85f && AtHeight(r,195));
        var mid=w.LastPose.Right.Target.Position.Y;
        await Follow(17,"wrist-down",r=>r.Right.Target.Weight>.84f && AtHeight(r,256));
        var low=w.LastPose.Right.Target.Position.Y;
        Check(high-mid>.27f && mid-low>.25f && high-low>.68f,"three distinct wrist heights");
        await Follow(18,"wrist-inward",r=>r.Right.Target.Position.X<.6f && r.Right.Target.Weight>.84f);
        await Follow(19,"wrist-chin",r=>r.Right.Target.Cup>.63f && r.Right.Target.Axis.X<-.73f && r.Right.Target.Weight>.88f && r.Left.Target.Weight<.02f);
        Page("wrist-chin");
        await Follow(20,"wrist-lift",r=>r.Right.Target.Cup<.24f && r.Right.Target.Weight>.85f);
        await Follow(21,"wrist-cover",r=>r.Right.Target.Position.Y>.28f && r.Right.Target.Forward>.85f && r.Right.Target.Weight>.88f);
        var stepsBefore=w.BridgeSteps;
        var pause=Stopwatch.StartNew();
        Page("wrist-cover");
        // Stall the dispatcher, while the independent synthetic camera and
        // CPU models keep running. No new hand can start at this position.
        Thread.Sleep(820);
        pause.Stop();
        w.FinalMirror.IsChecked=true;
        w.FinalMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Follow(21,"wrist-reflected",r=>r.Left.Target.Weight>.87f && r.Right.Target.Weight==0);
        Check(w.BridgeSteps>stepsBefore,"no palm observations during dispatcher pause");
        Mark($"tracked wrist during {pause.ElapsedMilliseconds} ms dispatcher pause, {w.BridgeSteps-stepsBefore} worker updates followed by mirror switch");
        w.FinalMirror.IsChecked=false;
        w.FinalMirror.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Follow(0,"wrist-release",r=>r.Left.Target.Weight<.01f && r.Right.Target.Weight<.01f);
        await Follow(11,"wrist-both",r=>r.Left.Target.Weight>.86f && r.Right.Target.Weight>.86f);
        Page("wrist-both");
        // WPF software screenshots can block the UI thread. Continue receiving
        // actual frames and require both the status and the mesh to recover.
        var detailsTimer=Stopwatch.StartNew();
        w.BlinkDetails.IsExpanded=true;
        bool DetailsVisible()
        {
            var point=w.LaneRates.TranslatePoint(new Point(0,w.LaneRates.ActualHeight),w.Scroller);
            var top=w.BlinkSignals.TranslatePoint(new Point(),w.Scroller);
            return w.BlinkDetails.IsExpanded && w.LaneRates.IsVisible && top.Y>=0 &&
                w.LaneRates.ActualHeight>=w.LaneRates.LineHeight*3-1 &&
                point.Y<=w.Scroller.ActualHeight+2 && point.Y>w.LaneRates.ActualHeight;
        }
        // Let the Fluent expander finish its reveal before reading pixels.
        await Task.Delay(650);
        await Until(()=>w.LaneRates.Text.Contains("手掌") && !w.LaneRates.Text.Contains("测量中") &&
            w.LaneRates.Text.Contains("帧/秒") && w.FinalState.Text.Contains("双手跟随中") &&
            w.LastPose.Left.Target.Weight>.86f && w.LastPose.Right.Target.Weight>.86f &&
            DetailsVisible(),"rates visible while both hands follow",7500);
        Mark($"expanded details, both wrists still tracked or reacquired after snapshot in {detailsTimer.ElapsedMilliseconds} ms");
        Mark("observed wrist throughput on synthetic input "+w.LaneRates.Text.Replace("\n"," | "));
        var rateShot=Page("wrist-rates");
        CheckDetailRows(rateShot,w.BlinkSignals,2);
        CheckDetailRows(rateShot,w.LaneRates,3);
        w.BlinkDetails.IsExpanded=false;
        await Follow(7,"wrist-absent",r=>runtime.Session?.Face?.Data.Seen==false && r.Left.Target.Weight<.01f && r.Right.Target.Weight<.01f);
        await Until(()=>w.FinalState.Text.Contains("请面向镜头") && !w.MouthState.Text.Contains("请面向镜头") &&
            w.MouthState.Text.Length==0 && !w.FinalState.Text.Contains("把手抬到") && !w.FinalState.Text.Contains("跟随中"),"single recovery prompt, no stale expression scores");
        Page("wrist-out-of-view");
        Mark("real CPU generated crop, continuous wrist, approach chin, face cover, reflection, release and both");
        // Reframe the same synthetic input to include both elbows and wrists.
        // Go back through the real controls and calibrate a second time.
        Volatile.Write(ref stimulus,8);
        await Until(()=>w.Preview.Source is BitmapSource {PixelHeight:600} &&
            runtime.Session?.Pose?.Data is { ElbowL.Visible:true,ElbowR.Visible:true,WristL.Visible:true,WristR.Visible:true },
            "uncropped forearms and wrists");
        Press(w.Previous);
        await Until(()=>w.CurrentStep==3 && !w.Busy && w.Next.IsEnabled,"recalibration page");
        w.LiveChoice.SelectedIndex=(int)TrackingMode.Full;
        await Until(()=>!w.Busy && w.Next.IsEnabled && runtime.Session?.PalmState.Detail?.Ready==true,"full mode retains finger tracking",45000);
        await Until(()=>w.Tracking.Text.Contains("手肘 2 / 2") && w.Tracking.Text.Contains("手腕 2 / 2"),"updated joint counters");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"calibration.png"));
        lastMark=-1;
        calibrationTimer.Restart();
        Press(w.Next);
        await Until(Calibrated,"full arm calibration");
        Mark($"full arm recalibration in {calibrationTimer.ElapsedMilliseconds} ms");
        await Until(()=>w.FinalState.Text.Contains("手臂已校准") && w.FinalState.Text.Contains("CPU") &&
            w.MouthState.Text.Contains("张嘴") && w.MouthState.Text.Contains('%') && w.LastPose.Lips.Max<.02f && w.LastPose.Smile<.03f,
            "both elbows calibrated and face at rest");
        Snapshot((FrameworkElement)w.Content,Path.Combine(output,"tracking.png"));
        Press(w.CalibrateBlink);
        Check(!w.Next.IsEnabled && w.BlinkInfo.Text.Contains("闭上"),"eye range instruction");
        Volatile.Write(ref stimulus,13);
        await Until(()=>w.BlinkInfo.Text.Contains("已校准") && w.Next.IsEnabled && w.LastPose.LeftEye==1 && w.LastPose.RightEye==1,
            "closed range capture",8000);
        w.BlinkDetails.IsExpanded=true;
        await Until(()=>w.BlinkSignals.Text.Contains("原始值") && w.BlinkSignals.Text.Contains("100"),"raw and mapped signals");
        await Task.Delay(650);
        var eyeShot=Page("closed-eyes");
        CheckDetailRows(eyeShot,w.BlinkSignals,2);
        CheckDetailRows(eyeShot,w.LaneRates,3);
        w.BlinkDetails.IsExpanded=false;
        Mark("separate eye calibration from generated closed eyes reaches both complete weights");
        await Follow(9,"shrug",r=>r.Right.Lift>.069f && Math.Abs(r.Left.Lift)<.012f);
        await Follow(10,"right",r=>r.Left.Upper< -55 && r.LeftEye>.17 && r.RightEye<.08);
        await Follow(8,"restored",r=>Math.Abs(r.Left.Upper+12)<.65f && r.LeftEye<.03 && r.Lips.Max<.03);
        Mark("resolution change, repeated calibration with two elbows and wrists, unilateral shrug, right wink and arm");
        Press(w.Next);
        await Until(()=>pet?.IsVisible==true,"desk entry");
        var window=pet!;
        Check(wizard==null && window.AllowsTransparency && window.Topmost && window.WindowStyle==WindowStyle.None,"overlay flags");
        Check(!window.ShowInTaskbar && tray?.Visible==true,"tray present");
        using(var again=new Runtime(runtime.DataPath))
            Check(again.Prefs.Usable && again.Prefs.CameraId=="two" && !again.Prefs.StartTracking && again.Prefs.Zero.ClosedL>0 && again.Prefs.Mode==TrackingMode.Full,"persisted restart with camera opt-in off");
        Mark("successful settings reload, transparent borderless topmost overlay");
        menu.Show(new Drawing.Point(12,12));
        await Task.Delay(120);
        using(var image=new Drawing.Bitmap(menu.Width,menu.Height))
        {
            menu.DrawToBitmap(image,new Drawing.Rectangle(0,0,menu.Width,menu.Height));
            image.Save(Path.Combine(output,"tray-menu.png"),Drawing.Imaging.ImageFormat.Png);
        }
        menu.Close();
        Mark("tray menu renders actions and actual execution devices");
        var updateSession=runtime.Session;
        int updateOpens=opens;
        for(int i=1;i<=3;i++)
        {
            acceptRelease=i==3;
            checkUpdates.PerformClick();
            Check(checking && !checkUpdates.Enabled,"updates must not block the UI");
            checkUpdates.PerformClick();
            await Until(()=>!checking,"manual update check");
            Check(updates.Requests==i && prompts==i && checkUpdates.Enabled &&
                checkUpdates.Text=="检查更新" && openedPages==(i==3?1:0) &&
                notice?.Status==(i==1?ReleaseStatus.Limited:ReleaseStatus.Available),
                "rate limit, recover, decline or open update");
        }
        Check(openedRelease?.AbsoluteUri=="https://github.com/wangling-miao/Yuzu/releases/tag/v99.10.2" &&
            runtime.Session==updateSession && updateOpens==opens,"only official stable release, camera unchanged");
        Mark("tray update check: simulated rate limit, retry, decline, confirm stable page, no socket or browser");
        updates.Dispose();
        var appSession=runtime.Session!;
        int openAtMenu=opens;
        long poseAtMenu=appSession.Pose?.Time??0;
        long faceAtMenu=appSession.Face?.Time??0;
        Check(compute.Enabled && recalibrate.Enabled && groups[Pipeline.Palm].Text?.Contains("手指")==true &&
            choices[(Pipeline.Palm,Backend.Auto)].Checked,"tray lists actual child devices and selected preference");
        choices[(Pipeline.Palm,Backend.CPU)].PerformClick();
        await Until(()=>!switching && runtime.Prefs.Hand==Backend.CPU &&
            appSession.PalmState.Detail?.Device==Backend.CPU && appSession.Face?.Time>faceAtMenu &&
            appSession.Pose?.Time>poseAtMenu,"running tray hand switch",45000);
        Check(runtime.Session==appSession && opens==openAtMenu && choices[(Pipeline.Palm,Backend.CPU)].Checked,
            "tray switch preserves session and peers");
        Mark("tray hand CPU choice reached both warmed models without replacing camera or stopping face and pose");
        settingsItem.PerformClick();
        await Until(()=>tool is DeviceSettings { IsLoaded:true,Busy:false },"tracking settings");
        var settings=(DeviceSettings)tool!;
        Check(settings.Hand.SelectedItem is Backend.CPU && settings.HandState.Text.Contains("手指") &&
            settings.HandState.Text.Contains("CPU") && settings.FaceState.Text.Contains("舌部"),"settings show actual devices");
        Snapshot((FrameworkElement)settings.Content,Path.Combine(output,"tracking-settings.png"));
        settings.More.IsExpanded=true;
        await Until(()=>settings.Timing.Text.Contains("手指") && settings.Timing.Text.Contains("舌部") &&
            settings.Timing.Text.Contains("ms") && settings.FaceState.Text.Contains("帧/秒"),"actual live rates in settings",12000);
        settings.More.BringIntoView();
        await Task.Delay(280);
        Snapshot((FrameworkElement)settings.Content,Path.Combine(output,"tracking-details.png"));
        settings.More.IsExpanded=false;
        var oldFace=runtime.Prefs;
        var peerHand=appSession.PalmState;
        var peerPose=appSession.PoseState;
        settings.UseTongue.IsChecked=false;
        Press(settings.ApplyFace);
        await Until(()=>!settings.Busy && !runtime.Prefs.TrackTongue && appSession.FaceState.Detail==null,
            "tongue switched off",45000);
        Check(runtime.Prefs==oldFace with { TrackTongue=false } && !settings.Tongue.IsEnabled &&
            appSession.FaceState.Ready && appSession==runtime.Session && opens==openAtMenu,
            "speech still active without tongue model");
        using(var reloaded=new Runtime(runtime.DataPath))
            Check(reloaded.Prefs==runtime.Prefs,"tongue disabled after restart");
        Snapshot((FrameworkElement)settings.Content,Path.Combine(output,"tongue-off.png"));
        settings.UseTongue.IsChecked=true;
        Press(settings.ApplyFace);
        await Until(()=>!settings.Busy && runtime.Prefs.TrackTongue && appSession.FaceState.Detail?.Ready==true,
            "tongue re-enabled",45000);
        Check(runtime.Prefs==oldFace && settings.Tongue.IsEnabled && appSession==runtime.Session && opens==openAtMenu &&
            ReferenceEquals(peerHand,appSession.PalmState) && ReferenceEquals(peerPose,appSession.PoseState),
            "toggle keeps neutral, peers and camera");
        Mark("live opt-out and re-enable of experimental tongue, preference persisted, same camera, hand and pose lanes");
        var beforeSensitivity=runtime.Prefs;
        var faceBefore=appSession.FaceState;
        settings.Hand.SelectedItem=Backend.Auto;
        settings.SpeechLevel.SelectedIndex=(int)MouthSensitivity.Responsive;
        Press(settings.ApplySpeech);
        Check(runtime.Prefs==beforeSensitivity with {Sensitivity=MouthSensitivity.Responsive} &&
            ReferenceEquals(appSession.FaceState,faceBefore) && runtime.Session==appSession && opens==openAtMenu &&
            settings.Hand.SelectedItem is Backend.Auto,"live sensitivity preserves calibration, processors and draft hand change");
        using(var restored=new Runtime(runtime.DataPath))
            Check(restored.Prefs==runtime.Prefs,"restored sensitivity");
        Mark("live speech sensitivity, persistent and independent of device choices");
        settings.Finger.SelectedItem=Backend.CPU;
        Press(settings.ApplyHand);
        await Until(()=>!settings.Busy && runtime.Prefs.Hand==Backend.Auto && runtime.Prefs.FingerDevice==Backend.CPU,
            "per-child hand selection",45000);
        Check(runtime.Session==appSession && opens==openAtMenu,"settings kept camera");
        var known=runtime.Prefs;
        using(var reloaded=new Runtime(runtime.DataPath))
            Check(reloaded.Prefs==known,"hand preference restored");
        if(!runtime.Available.Amd)
        {
            DeviceUi.BackendBox(settings.Hand,Backend.AMD,available:runtime.Available);
            Press(settings.ApplyHand);
            await Until(()=>!settings.Busy && settings.Status.Text.Contains("保留"),"failed AMD trial",45000);
            Check(runtime.Prefs==known && runtime.Session==appSession && appSession.PalmState.Ready,
                "failed switch preserved live hand tracking");
            Snapshot((FrameworkElement)settings.Content,Path.Combine(output,"keep-device.png"));
            settings.Hand.SelectedItem=known.Hand;
        }
        settings.PoseSize.SelectedItem=PoseVariant.Small;
        await Until(()=>!settings.Busy && settings.Acquire.IsVisible,"uninstalled pose variant");
        Check(!settings.Offline.IsEnabled && !settings.ApplyPose.IsEnabled,"pose variant requires consent and verification");
        settings.Consent.IsChecked=true;
        settings.Consent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        settings.PickModel=_=>Path.Combine(weights,ModelStore.PoseName);
        Press(settings.Offline);
        await Until(()=>!settings.Busy && settings.Status.Text.Contains("校验失败"),"mismatched model digest");
        Check(!settings.ApplyPose.IsEnabled && runtime.Prefs==known && appSession.PoseState.Ready &&
            opens==openAtMenu && runtime.Session==appSession,"wrong pose leaves choice, stream and session intact");
        settings.Acquire.BringIntoView();
        await Task.Delay(180);
        Snapshot((FrameworkElement)settings.Content,Path.Combine(output,"pose-variant-error.png"));
        settings.PoseSize.SelectedItem=PoseVariant.Nano;
        await Until(()=>!settings.Busy && settings.ApplyPose.IsEnabled && !settings.Acquire.IsVisible,"cached nano");
        Mark("settings device persistence, failed trial recovery, explicit model consent, reject wrong size and reuse cache");
        Press(settings.Recalibrate);
        await Until(()=>tool is Recalibrate {IsLoaded:true},"settings calibration entry");
        var editor=(Recalibrate)tool!;
        Check(wizard==null && editor.Preview.Source==null && opens==openAtMenu,"independent entry without initial preview");
        Press(editor.Open);
        await Until(()=>editor.Preview.Source!=null && editor.Actions.IsEnabled,"borrow running camera");
        Press(editor.Neutral);
        await Until(()=>editor.Apply.IsEnabled,"independent neutral",17000);
        Snapshot((FrameworkElement)editor.Content,Path.Combine(output,"recalibration.png"));
        Press(editor.Undo);
        await Until(()=>!switching && tool==null,"cancel recalibration");
        Check(runtime.Prefs==known && runtime.Session==appSession && opens==openAtMenu &&
            appSession.TakePreview()==null,"cancel discards draft and disables preview");
        Mark("settings recalibration preview borrows original session and cancellation discards a ready draft");

        render.Stop();
        foreach(string name in new[]{"Mint","Orbit"})
        {
            ChangeModel(Runtime.Bundled(name));
            var rig=Rig.Neutral with {Right=new Arm(.09f,89,165,.11f),RightEye=1,Jaw=.7f,Smile=.8f,Roll=6};
            window.Frame(rig,0,false);
            await Task.Delay(90);
            var bitmap=Snapshot(window.Stage,Path.Combine(output,name+".png"));
            byte[] pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];
            bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);
            int clear=0,visible=0;
            for(int i=3;i<pixels.Length;i+=4) { if(pixels[i]==0) clear++; if(pixels[i]>160) visible++; }
            Check(clear>pixels.Length/32 && visible>pixels.Length/64,"transparent alpha coverage "+clear+"/"+visible);
            Mark(name+" switched and rendered, clear pixels "+clear+", visible "+visible);
        }
        double original=window.Zoom;
        window.Resize(original+.2,true);
        Check(window.Zoom>original,"resize");
        window.Left=3; window.Top=4;
        pass.PerformClick();
        Check(window.ClickThrough,"click-through");
        Restore();
        Check(!window.ClickThrough && window.Left!=3,"restore via tray");
        pin.PerformClick();
        Check(!window.Topmost,"toggle topmost");
        Mark("scale, reposition, Win32 pass-through, tray restore, topmost");
        await ToggleAsync();
        Check(runtime.Session==null && releases==opens,"pause and release");
        int pausedAt=opens;
        var savedAtPause=runtime.Prefs;
        recalibrate.PerformClick();
        await Until(()=>tool is Recalibrate {IsLoaded:true},"tray calibration entry");
        editor=(Recalibrate)tool!;
        Check(opens==pausedAt && runtime.Session==null && editor.Preview.Source==null,"paused preview needs start");
        occupied=true;
        Press(editor.Open);
        await Until(()=>editor.Open.IsEnabled && editor.Hint.Text.Contains("占用"),"recalibration camera busy");
        Check(runtime.Prefs==savedAtPause && runtime.Session==null && releases==opens && !editor.Apply.IsEnabled,
            "failed preview does not save or leave camera open");
        occupied=false;
        Volatile.Write(ref stimulus,8);
        Press(editor.Open);
        await Until(()=>editor.Preview.Source!=null && editor.Actions.IsEnabled,"start paused preview",60000);
        Press(editor.Neutral);
        await Until(()=>editor.Apply.IsEnabled,"paused neutral",17000);
        Press(editor.Blink);
        Volatile.Write(ref stimulus,13);
        await Until(()=>editor.Apply.IsEnabled && editor.Hint.Text.Contains("已记下闭眼"),"independent eyes",8000);
        Press(editor.Apply);
        await Until(()=>tool==null && !switching && releases==opens,"saved paused preview exits");
        Check(editor.Saved && runtime.Prefs.Zero.ClosedL>0 && runtime.Prefs.Zero.ElbowsCalibrated &&
            runtime.Prefs==(savedAtPause with { Zero=runtime.Prefs.Zero }) && runtime.Session==null,
            "paused recalibration changed only baseline");
        using(var reloaded=new Runtime(runtime.DataPath)) Check(reloaded.Prefs==runtime.Prefs,"saved calibration survived restart");
        Volatile.Write(ref stimulus,8);
        Mark("tray preview opt-in, busy recovery, arm and eyes save only the new baseline, restores paused camera");

        await ToggleAsync();
        Check(runtime.Session?.BothReady==true,"restart");
        Mark("pause, camera release and restart");
        await ToggleAsync();
        int before=opens;
        var savedFull=runtime.Prefs;
        runtime.Save(savedFull with { Mode=TrackingMode.Raise });
        UpdateMenu();
        wristMode.PerformClick();
        Check(runtime.Prefs.Mode==TrackingMode.Wrist && opens==before && runtime.Session==null,"near switch must not open camera");
        using(var changed=new Runtime(runtime.DataPath))
            Check(changed.Prefs.Mode==TrackingMode.Wrist && changed.Prefs.Zero==savedFull.Zero,"wrist switch saved calibration");
        await ToggleAsync();
        var liveSession=runtime.Session;
        Check(liveSession?.PalmState.Ready==true,"saved wrist mode opens three lanes");
        wristMode.PerformClick();
        Check(runtime.Prefs.Mode==TrackingMode.Raise && runtime.Session==liveSession && opens==before+1,
            "wrist switch must reuse session");
        await ToggleAsync();
        runtime.Save(savedFull);
        UpdateMenu();
        before=opens;
        Mark("tray switches preset and wrist modes without opening or replacing camera, preserves profile on restart");
        var previousRuntime=runtime;
        runtime=new Runtime(previousRuntime.DataPath) {
            Cameras=previousRuntime.Cameras,CameraFactory=previousRuntime.CameraFactory };
        previousRuntime.Dispose();
        await StartForUserAsync(false);
        Check(wizard==null && pet?.IsVisible==true && opens==before && runtime.Session==null,
            "restart must honor camera opt-out");
        await StartForUserAsync(true);
        await Until(()=>pet!.ShowingDemo,"offline demo label");
        await Task.Delay(1180);
        Snapshot((FrameworkElement)window.Content,Path.Combine(output,"offline-demo.png"));
        Check(opens==before && runtime.Session==null && status.Text is { } label && !label.Contains("CPU"),"demo opened camera or claimed tracking");
        demoItem.PerformClick();
        await Until(()=>!pet!.ShowingDemo,"stop offline demo");
        Mark("offline demo started and stopped without opening camera or claiming a backend");
        await ToggleAsync();
        Check(runtime.Session?.BothReady==true && activeCamera=="two","restart after reloading settings");
        await ToggleAsync();
        runtime.Save(runtime.Prefs with { StartTracking=true });
        previousRuntime=runtime;
        runtime=new Runtime(previousRuntime.DataPath) {
            Cameras=previousRuntime.Cameras,CameraFactory=previousRuntime.CameraFactory };
        previousRuntime.Dispose();
        before=opens;
        await StartForUserAsync(false,allowAutoStart:false);
        Check(opens==before && runtime.Session==null && runtime.Prefs.StartTracking,
            "installer launch must not open a camera or change opt-in");
        Mark("installer launch preserves opt-in without opening a camera");
        await StartForUserAsync(false);
        Check(wizard==null && opens==before+1 && activeCamera=="two" && runtime.Session?.BothReady==true,"explicit camera opt-in ignored");
        Mark("opt-in restart opened only the selected synthetic device");
        Mark("settings restart through standard startup, wizard skipped, opt-out respected");
        Check(depthFailures.Count==0,"WPF pixel regression: "+string.Join(" | ",depthFailures));
        leave.PerformClick();
        await Until(()=>releases==opens,"quit release");
    }

    // This handler is used exclusively by --self-test. It never opens a socket.
    sealed class SmokeRelease:HttpMessageHandler
    {
        internal int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.Method!=HttpMethod.Get || request.RequestUri!=ReleaseChecker.Latest || request.Content!=null ||
               request.Headers.Authorization!=null || request.Headers.Contains("Cookie"))
                throw new InvalidOperationException("unexpected update request");
            Requests++;
            await Task.Delay(80,token).ConfigureAwait(false);
            return new HttpResponseMessage(Requests==1?HttpStatusCode.TooManyRequests:HttpStatusCode.OK) {
                RequestMessage=request, Content=new StringContent("""{"tag_name":"v99.10.2","draft":false,"prerelease":false}""") };
        }
    }

    sealed class SmokeNetwork : HttpMessageHandler
    {
        int requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            if(request.Method!=HttpMethod.Get || request.RequestUri!=ModelStore.Pose.Url || request.Content!=null)
                throw new InvalidOperationException("unexpected download request");
            return Task.FromResult(new HttpResponseMessage(++requests==1?HttpStatusCode.BadGateway:HttpStatusCode.OK) {
                RequestMessage=request, Content=new ByteArrayContent(new byte[]{1,2,3}) });
        }
    }

    sealed class SyntheticCamera(Action<string> started,Action released,bool busy,Func<int> stimulus):ICamera
    {
        CancellationTokenSource? stop;
        Task? work;
        public Task OpenAsync(string id,Action<VideoFrame> frame,Action<Exception> fault,CancellationToken token)
        {
            started(id);
            if (busy) throw new System.Runtime.InteropServices.COMException("busy",unchecked((int)0x80070020));
            stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            // All frames are generated and borrowed on this private test loop.
            var ct=stop.Token;
            work=Task.Run(async ()=>
            {
                using var neutral=Synthetic.Draw();
                using var open=Synthetic.Draw(jaw:1);
                using var round=Synthetic.Draw(jaw:.56f,mouthWidth:.58f);
                using var wide=Synthetic.Draw(jaw:.18f,mouthWidth:1.42f);
                using var closed=Synthetic.Draw(compression:1);
                using var purse=Synthetic.Draw(jaw:.11f,mouthWidth:.52f);
                using var left=Synthetic.Draw(height:342,nearHands:1,palmOffset:116,leftBlink:1);
                using var blank=new VideoFrame(640,480,0);
                blank.Bytes.AsSpan().Fill(123);
                using var full=Synthetic.Draw(height:600);
                using var shrug=Synthetic.Draw(height:600,shrug:1);
                using var right=Synthetic.Draw(height:600,rightLift:1,rightBlink:1);
                using var both=Synthetic.Draw(height:342,nearHands:3,palmOffset:116);
                using var lowered=Synthetic.Draw(height:342,nearHands:3,palmOffset:127,wristY:291);
                using var eyes=Synthetic.Draw(height:600,shut:1);
                using var side=Synthetic.CloseWrist("side");
                using var up=Synthetic.CloseWrist("up");
                using var middle=Synthetic.CloseWrist("middle");
                using var down=Synthetic.CloseWrist("down");
                using var toward=Synthetic.CloseWrist("toward");
                using var chin=Synthetic.CloseWrist("chin");
                using var lift=Synthetic.CloseWrist("lift");
                using var cover=Synthetic.CloseWrist("cover");
                using var quiet=Synthetic.Draw(jaw:.06f);
                using var tipRight=Synthetic.Draw(jaw:.44f,tongue:1,tongueX:1);
                using var tipLeft=Synthetic.Draw(jaw:.44f,tongue:1,tongueX:-1);
                using var tipDown=Synthetic.Draw(jaw:.44f,tongue:1,tongueUp:-1);
                using var tipUp=Synthetic.Draw(jaw:.44f,tongue:1,tongueUp:1);
                VideoFrame[] sequence=[neutral,open,round,wide,closed,purse,left,blank,full,shrug,right,both,lowered,eyes,
                    side,up,middle,down,toward,chin,lift,cover,quiet,tipRight,tipLeft,tipDown,tipUp];
                try
                {
                    while(!ct.IsCancellationRequested)
                    {
                        var data=sequence[stimulus()];
                        using var copy=new VideoFrame(data.Width,data.Height,Environment.TickCount64);
                        Buffer.BlockCopy(data.Bytes,0,copy.Bytes,0,data.ByteCount);
                        frame(copy);
                        await Task.Delay(65,ct);
                    }
                }
                catch(OperationCanceledException) { }
                catch(Exception ex) { fault(ex); }
            });
            return Task.CompletedTask;
        }
        public async ValueTask DisposeAsync()
        {
            stop?.Cancel();
            if(work!=null) await work;
            stop?.Dispose();
            released();
        }
    }
}
