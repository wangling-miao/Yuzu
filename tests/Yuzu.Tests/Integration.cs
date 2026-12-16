using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Yuzu.Core;

namespace Yuzu.Tests;

internal static class Integration
{
    public static async Task Downloads()
    {
        string temp=Directory.CreateTempSubdirectory("Yuzu-fetch-").FullName;
        try
        {
            using var client=new HttpClient(new HttpClientHandler {UseCookies=false});
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Yuzu-Desktop/0.1");
            var store=new ModelStore(Path.Combine(temp,"missing"),temp,client);
            foreach (var package in new[]{ModelStore.Face,ModelStore.Palm,ModelStore.Hand,ModelStore.Pose})
            {
                await store.DownloadAsync(package,null,default);
                Console.WriteLine($"PASS HTTPS import {package.Url.Host} {package.Sha256}");
            }
            if(!store.Inspect().Ready || store.Inspect().HandFile==null) throw new InvalidOperationException("model verification failed");
            Console.WriteLine("PASS installed the six upstream models from their original HTTPS sources");
        }
        finally { Directory.Delete(temp,true); }
    }

    public static void Blender(string file)
    {
        var avatar=Glb.Load(file);
        var part=avatar.Parts.Single();
        if(!avatar.IndependentBlink || !avatar.HasSmile || part.Skin==null || part.Surface.Colors==null ||
            !part.Skin.Weights.Any(w=>Math.Abs(w-.25f)<.001f))
            throw new InvalidDataException("Missing Blender skin, color, shape or mixed weight");
        if(!part.Surface.Colors.Any(c=>Math.Abs(c.X-.65)<.002 && Math.Abs(c.Y-.39)<.002 && c.W==1))
            throw new InvalidDataException("COLOR_0 was not read as linear RGB");
        var initial=avatar.Vertices(part);
        var left=avatar.JointPosition("leftHand"); var right=avatar.JointPosition("rightHand");
        var rig=Rig.Neutral with { Right=new(0,90,180,0),RightEye=1 };
        foreach(bool mirror in new[]{false,true})
        {
            avatar.Apply(mirror?rig.Reflect():rig);
            var points=avatar.Vertices(part);
            double Movement(Expression eye)
            {
                var offsets=part.Shapes.Single(sh=>sh.Channel==eye).Offsets;
                return Enumerable.Range(0,offsets.Length).Where(i=>offsets[i].Length()>.001)
                    .Average(i=>Vector3.Distance(initial[i],points[i]));
            }
            double leftEye=Movement(Expression.LeftBlink),rightEye=Movement(Expression.RightBlink);
            var dl=Vector3.Distance(left,avatar.JointPosition("leftHand"));
            var dr=Vector3.Distance(right,avatar.JointPosition("rightHand"));
            if((mirror?dr:dl)<.4f || (mirror?dl:dr)>.0001f || (mirror?rightEye:leftEye)<.03 ||
               (mirror?leftEye:rightEye)>.0001)
                throw new InvalidDataException("Unexpected contralateral movement");
            Console.WriteLine($"PASS Blender T-pose mirror={mirror} eye movement L={leftEye:F4} R={rightEye:F4} hand L={dl:F4} R={dr:F4}");
        }
        if(part.Shapes.Length>4)
        {
            int[] lips=part.Shapes.Single(x=>x.Channel==Expression.Jaw).Offsets
                .Select((v,i)=>(v,i)).Where(x=>x.v.Length()>.001).Select(x=>x.i).ToArray();
            (float left,float right,float height,float depth) Mouth(LipPose mouth,float jaw=0)
            {
                avatar.Apply(Rig.Neutral with { Lips=mouth,Jaw=jaw });
                var points=avatar.Vertices(part);
                return (lips.Max(i=>points[i].X),lips.Min(i=>points[i].X),
                    lips.Max(i=>points[i].Y)-lips.Min(i=>points[i].Y),lips.Average(i=>points[i].Z));
            }
            var rest=Mouth(default);
            var opened=Mouth(default,.8f);
            var rounded=Mouth(new(.8f,0,0,0,0),.45f);
            var puckered=Mouth(new(0,.9f,0,0,0));
            var closed=Mouth(new(0,0,0,0,.9f));
            var stretch=new LipPose(0,0,.8f,0,0);
            var l=Mouth(stretch); var r=Mouth(stretch.Reflect());
            if (part.Shapes.Length!=9 || opened.height<rest.height+.03f || rounded.left>=rest.left-.01f ||
                puckered.depth<rest.depth+.012f || closed.height>rest.height*.5f ||
                l.left<rest.left+.012f || Math.Abs(l.right-rest.right)>.0001f ||
                r.right>rest.right-.012f || Math.Abs(r.left-rest.left)>.0001f)
                throw new InvalidDataException("Blender articulation or unilateral lip direction");
            Console.WriteLine($"PASS Blender lip height rest/open/close {rest.height:F4}/{opened.height:F4}/{closed.height:F4}, " +
                $"round width {rounded.left-rounded.right:F4}, pucker forward {puckered.depth-rest.depth:F4}, " +
                $"left stretch {l.left-rest.left:F4}/{l.right-rest.right:F4}, mirrored {r.left-rest.left:F4}/{r.right-rest.right:F4}");
        }
        Console.WriteLine($"PASS Blender {part.Positions.Length} vertices, {part.Skin.Joints.Length} skin joints, {part.Shapes.Length} morph targets, linear COLOR_0");
    }

    public static void Variants(string directory,string temp)
    {
        using var stream=File.OpenRead(Path.Combine(directory,"Mint.glb"));
        using var reader=new BinaryReader(stream);
        stream.Position=12;
        int len=reader.ReadInt32();
        stream.Position+=4;
        byte[] json=reader.ReadBytes(len);
        byte[] tail=reader.ReadBytes((int)(stream.Length-stream.Position));
        string path=Path.Combine(temp,"fixture.vrm");
        Avatar Build(Action<JsonNode> edit)
        {
            var root=JsonNode.Parse(json)!;
            edit(root);
            byte[] changed=Encoding.UTF8.GetBytes(root.ToJsonString());
            int size=(changed.Length+3)&~3;
            using (var output=new BinaryWriter(File.Create(path)))
            {
                output.Write(0x46546c67); output.Write(2); output.Write(20+size+tail.Length);
                output.Write(size); output.Write(0x4e4f534a); output.Write(changed);
                for(int i=changed.Length;i<size;i++) output.Write((byte)32);
                output.Write(tail);
            }
            return Glb.Load(path);
        }
        void Reject(Action<JsonNode> change)
        {
            try { Build(change); }
            catch(InvalidDataException) { return; }
            throw new InvalidOperationException("bad model accepted");
        }
        var noDigits=Build(root=>{
            foreach(var item in root["nodes"]!.AsArray())
            {
                string name=item!["name"]!.ToString();
                if(new[]{"Thumb","Index","Middle","Ring","Little"}.Any(d=>name.Contains(d,StringComparison.Ordinal)))
                    item["name"]="ordinaryNode";
            }
        });
        var lifted=DemoMotion.Hand(.84f,.41f,.87f);
        noDigits.Apply(lifted with { Right=lifted.Right with { Hand=HandMotion.Decode(HandTests.Build(true),true) } });
        var open=noDigits.Transform(noDigits.Bones["leftHand"]);
        noDigits.Apply(lifted with { Right=lifted.Right with { Hand=HandMotion.Decode(HandTests.Build(true,170),true) } });
        var reverse=noDigits.Transform(noDigits.Bones["leftHand"]);
        if(noDigits.TrackedDigits!=0 || Vector3.Distance(open.Translation,reverse.Translation)>.0001f ||
            Vector3.Dot(Vector3.TransformNormal(Vector3.UnitX,open),Vector3.TransformNormal(Vector3.UnitX,reverse))>-.7f)
            throw new InvalidOperationException("legacy wrist rotation and pivot");
        var partial=Build(root=>{
            foreach(var item in root["nodes"]!.AsArray())
                item!["name"]=item["name"]!.ToString() switch {
                    "LeftThumbProximal"=>"ordinaryA","RightIndexDistal"=>"ordinaryB",
                    "LeftIndexProximal"=>"mixamorig:LeftHandIndex1","LeftIndexIntermediate"=>"Index.02.L",
                    "RightLittleDistal"=>"J_Bip_R_Pinky3",var name=>name
                };
        });
        if(partial.TrackedDigits!=9 || !partial.Bones.ContainsKey("rightLittleDistal"))
            throw new InvalidOperationException("digit alias / partial chain");
        partial.Apply(lifted with { Right=lifted.Right with { Hand=HandMotion.Decode(HandTests.Build(true,80,1),true) } });
        if(partial.Parts.Any(part=>partial.Vertices(part).Any(v=>!float.IsFinite(v.X+v.Y+v.Z))))
            throw new InvalidOperationException("partial finger chain");
        var custom=Build(root=>{
            int mesh=root["nodes"]![13]!["mesh"]!.GetValue<int>();
            root["meshes"]![mesh]!.AsObject().Remove("extras");
            var names=new JsonObject();
            int index=0;
            foreach(string name in new[]{"Tongue_Out","tongue.L","tongue.R","TongueUp","TongueDown"})
                names[name]=new JsonObject{["morphTargetBinds"]=new JsonArray(
                    new JsonObject{["node"]=13,["index"]=index++,["weight"]=.75f})};
            root["extensions"]=new JsonObject{["VRMC_vrm"]=new JsonObject{
                ["humanoid"]=new JsonObject{["humanBones"]=new JsonObject()},
                ["expressions"]=new JsonObject{["custom"]=names}}};
        });
        if(!custom.Supports(Expression.TongueOut) || !custom.Supports(Expression.TongueLeft) ||
            !custom.Supports(Expression.TongueRight) || !custom.Supports(Expression.TongueUp) ||
            !custom.Supports(Expression.TongueDown))
            throw new InvalidOperationException("VRM custom expression mapping");
        var legacy=Build(root=>{
            int mesh=root["nodes"]![13]!["mesh"]!.GetValue<int>();
            root["meshes"]![mesh]!.AsObject().Remove("extras");
        });
        var rest=legacy.Parts.Select(p=>legacy.Vertices(p).ToArray()).ToArray();
        legacy.Apply(Rig.Neutral with { Tongue=new(.87f,0,-.8f) });
        if(legacy.Supports(Expression.TongueOut) || legacy.Parts.Where((p,i)=>!legacy.Vertices(p).SequenceEqual(rest[i])).Any())
            throw new InvalidOperationException("unnamed tongue channel affected legacy model");
        var noShoulders=Build(root=>{
            root["nodes"]![2]!["name"]="passiveCollarA";
            root["nodes"]![6]!["name"]="passiveCollarB";
        });
        if(noShoulders.Bones.ContainsKey("leftShoulder")) throw new InvalidOperationException("shoulder alias mismatch");

        // Minimal VRMC_vrm binding fixture: deliberately remove semantic node
        // and shape names. This exercises the mapping, not full VRM conformance.
        var model=Build(root=>{
            var human=new JsonObject();
            var presets=new JsonObject();
            string[] keys=["root","head","rightShoulder","rightUpperArm","rightLowerArm","rightHand",
                           "leftShoulder","leftUpperArm","leftLowerArm","leftHand"];
            for(int i=1;i<keys.Length;i++)
            {
                root["nodes"]![i]!["name"]="Joint"+i;
                human[keys[i]]=new JsonObject{["node"]=i};
            }
            for(int i=10;i<=12;i++)
            {
                int mesh=root["nodes"]![i]!["mesh"]!.GetValue<int>();
                root["meshes"]![mesh]!.AsObject().Remove("extras");
                presets[i==10?"blinkRight":i==11?"blinkLeft":"aa"]=new JsonObject {
                    ["morphTargetBinds"]=new JsonArray(new JsonObject {["node"]=i,["index"]=0,["weight"]=1})};
            }
            root["extensions"]=new JsonObject{["VRMC_vrm"]=new JsonObject{
                ["humanoid"]=new JsonObject{["humanBones"]=human},
                ["expressions"]=new JsonObject{["preset"]=presets}}};
        });
        if(!model.IndependentBlink || model.HasSmile || model.Bones["leftLowerArm"]!=8)
            throw new InvalidOperationException("VRM mapping failed");
        if(model.Supports(Expression.Funnel) || !model.Supports(Expression.Jaw))
            throw new InvalidOperationException("legacy jaw-only binding");
        var jawOnly=model.Parts.First(p=>p.Shapes.Any(sh=>sh.Channel==Expression.Jaw));
        var quiet=model.Vertices(jawOnly);
        model.Apply(Rig.Neutral with {Lips=new(1,0,.2f,.2f,0)});
        if(!model.Vertices(jawOnly).SequenceEqual(quiet)) throw new InvalidOperationException("legacy unsupported key");
        model.Apply(Rig.Neutral with {Jaw=.9f});
        if(model.Vertices(jawOnly).SequenceEqual(quiet)) throw new InvalidOperationException("legacy jaw regression");
        var common=Build(root=>{
            var key=root["meshes"]![root["nodes"]![12]!["mesh"]!.GetValue<int>()]!["extras"]!["targetNames"]!;
            key[4]="mouthStretch";
            key[5]="unknown";
        });
        common.Apply(Rig.Neutral with {Lips=new(0,0,.8f,.4f,0)});
        if(!common.Supports(Expression.Stretch) || Math.Abs(common.Weight(Expression.Stretch)-.6f)>.001)
            throw new InvalidOperationException("combined mouthStretch");
        Console.WriteLine("PASS legacy jaw-only and combined horizontal stretch");
        Reject(root=>root["nodes"]![1]!["name"]="absent");
        Reject(root=>root["nodes"]![1]!["children"]!.AsArray().Add(0));
        Reject(root=>root["buffers"]![0]!["uri"]="https://example.invalid/forbidden.bin");
        Reject(root=>root["bufferViews"]![0]!["byteOffset"]=int.MaxValue);
        Reject(root=>root["accessors"]![0]!["count"]=int.MaxValue);
        Console.WriteLine("PASS VRM preset mapping fixture, missing shoulder, missing smile, malformed hierarchy, external URI, bounds");
    }
}
