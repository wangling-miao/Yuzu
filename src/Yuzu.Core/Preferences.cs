using System.Text.Json;

namespace Yuzu.Core;

// Values are persisted. Never reorder the original three modes.
public enum TrackingMode { Full = 0, Raise = 1, Face = 2, Wrist = 3 }

public static class Modes
{
    public static bool UsesPalm(this TrackingMode mode)=>mode is TrackingMode.Raise or TrackingMode.Wrist;
}

public sealed record Preferences
{
    public int Version { get; init; } = 1;
    public bool Complete { get; init; }
    public string CameraId { get; init; } = "";
    public bool Mirror { get; init; } = true;
    public TrackingMode Mode { get; init; } = TrackingMode.Full;
    public bool PreviewMirror { get; init; } = true;
    public Backend Face { get; init; } = Backend.Auto;
    public Backend Pose { get; init; } = Backend.Auto;
    public Backend Hand { get; init; } = Backend.Auto;
    // Null follows the group. Older profiles specifying only a face device
    // can keep it even when the additional tongue model needs a CPU.
    public Backend? TongueDevice { get; init; } = Backend.Auto;
    public Backend? FingerDevice { get; init; }
    public bool TrackTongue { get; init; } = true;
    public bool TrackFingers { get; init; } = true;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesFingers=>Mode!=TrackingMode.Face && TrackFingers;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsPalm=>Mode.UsesPalm() || UsesFingers;
    public PoseVariant PoseModel { get; init; } = PoseVariant.Nano;
    public int FaceRate { get; init; } = 30;
    public int PoseRate { get; init; } = 15;
    public MouthSensitivity Sensitivity { get; init; }
    public Neutral Zero { get; init; } = new();
    public double Size { get; init; } = 1;
    public bool Topmost { get; init; } = true;
    public bool StartTracking { get; init; }
    public string AvatarPath { get; init; } = "";
    public double? Left { get; init; }
    public double? Top { get; init; }
    public bool Usable => Complete && Version == 1 && !string.IsNullOrWhiteSpace(CameraId) &&
        Enum.IsDefined(Hand) && (TongueDevice==null || Enum.IsDefined(TongueDevice.Value)) &&
        (FingerDevice==null || Enum.IsDefined(FingerDevice.Value)) &&
        Enum.IsDefined(PoseModel) && Enum.IsDefined(Sensitivity) && Enum.IsDefined(Mode) && Enum.IsDefined(Face) && Enum.IsDefined(Pose) && FaceRate is >= 5 and <= 60 && PoseRate is >= 5 and <= 60 &&
        Zero is { Valid: true } && Size is >= .55 and <= 2.5;

    public static Preferences Load(string path)
    {
        try
        {
            using var file=File.OpenRead(path);
            if (file.Length<65536 && JsonSerializer.Deserialize<Preferences>(file) is { Usable: true } prefs)
                return prefs;
        }
        catch (Exception e) when (e is JsonException or UnauthorizedAccessException or IOException) { }
        return new();
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,JsonSerializer.Serialize(this));
            File.Move(temp,path,true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
