using System.Text.Json;
namespace VideoAudioEnhancer;

internal sealed record Preferences(int Mode=0, decimal Gain=5, decimal Peak=-1, bool AllAudio=false,
    bool Subtitles=true, int Codec=0, bool Stereo=false, bool CompareLufs=true,
    decimal PreviewStart=0, string Destination="", string? FfmpegFolder=null, CompressorSettings? Compressor=null)
{
    private static string PathName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VideoAudioEnhancer","1.1","config.json");
    public static Preferences Load()
    {
        try { return JsonSerializer.Deserialize<Preferences>(File.ReadAllText(PathName)) ?? new(); }
        catch { return new(); }
    }
    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        string temp=PathName+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(this,new JsonSerializerOptions {WriteIndented=true}));
        File.Move(temp,PathName,true);
    }
}
