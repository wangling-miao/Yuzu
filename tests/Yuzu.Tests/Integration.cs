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
            foreach (var package in new[]{ModelStore.Face,ModelStore.Pose})
            {
                await store.DownloadAsync(package,null,default);
                Console.WriteLine($"PASS HTTPS import {package.Url.Host} {package.Sha256}");
            }
            if(!store.Inspect().Ready) throw new InvalidOperationException("model verification failed");
            Console.WriteLine("PASS installed all four models from their original HTTPS sources");
        }
        finally { Directory.Delete(temp,true); }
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
        Reject(root=>root["nodes"]![1]!["name"]="absent");
        Reject(root=>root["nodes"]![1]!["children"]!.AsArray().Add(0));
        Reject(root=>root["buffers"]![0]!["uri"]="https://example.invalid/forbidden.bin");
        Reject(root=>root["bufferViews"]![0]!["byteOffset"]=int.MaxValue);
        Reject(root=>root["accessors"]![0]!["count"]=int.MaxValue);
        Console.WriteLine("PASS VRM preset mapping fixture, missing shoulder, missing smile, malformed hierarchy, external URI, bounds");
    }
}
