using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Text;

namespace VideoAudioEnhancer;

internal enum AudioMode { Manual, Automatic, Compressor, Normalize, Full, ManualLimiter, Custom }
internal record CompressorSettings(double Threshold = -20, double Makeup = 4, double Knee = 5,
    double Ratio = 10, double Lookahead = 1, double Attack = 10, double Release = 150, bool Normalize = false);
internal record Options(AudioMode Mode, double Gain, double Peak, bool AllAudio, bool Subtitles, bool Aac,
    bool Stereo, bool CompareLufs, CompressorSettings Compressor);
internal record MediaStream(int Index, string Type, string Codec, int Channels, string Disposition, bool Default, double Start, int SampleRate);
internal record MediaInfo(double Duration, List<MediaStream> Streams);
internal record AudioPlan(MediaStream Stream, string Filter, double Gain);

internal sealed class AudioProcessor
{
    private readonly string ffmpeg, ffprobe;
    private readonly Action<string> log;
    public AudioProcessor(string ffmpeg, string ffprobe, Action<string> log)
    { this.ffmpeg = ffmpeg; this.ffprobe = ffprobe; this.log = log; }
    private static string N(double d) => d.ToString("0.########", CultureInfo.InvariantCulture);
    private static double Num(JsonElement e, string key, double fallback = 0)
        => e.TryGetProperty(key, out var p) && double.TryParse(p.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : fallback;
    private static string Str(JsonElement e, string key) => e.TryGetProperty(key, out var p) ? p.ToString() : "";
    public static (string Ffmpeg, string Ffprobe)? FindTools(string? folder = null)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(folder)) dirs.Add(folder);
        else {
            dirs.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg"));
            dirs.Add(AppContext.BaseDirectory);
            dirs.Add(@"C:\ffmpeg\bin");
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator));
        }
        foreach (var dir in dirs.Where(d => !string.IsNullOrWhiteSpace(d)))
        {
            var a = Path.Combine(dir.Trim('"'), "ffmpeg.exe");
            var b = Path.Combine(dir.Trim('"'), "ffprobe.exe");
            if (File.Exists(a) && File.Exists(b)) return (Path.GetFullPath(a), Path.GetFullPath(b));
        }
        return null;
    }
    private async Task<(string Output, string Error)> RunAsync(string exe, IEnumerable<string> args,
        CancellationToken ct, Action<double>? time = null)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        foreach (string s in args) psi.ArgumentList.Add(s);
        using var p = new Process { StartInfo = psi };
        if (!p.Start()) throw new InvalidOperationException("Não foi possível iniciar " + Path.GetFileName(exe));
        using var reg = ct.Register(() => { try { if (!p.HasExited) p.Kill(true); } catch { } });
        var stdout = new StringBuilder();
        var errors = new Queue<string>();
        async Task ReadOut()
        {
            while (await p.StandardOutput.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                if (time == null) stdout.AppendLine(line);
                else if (line.StartsWith("out_time_us=") && long.TryParse(line[12..], out var us))
                    time(Math.Max(0, us / 1e6));
            }
        }
        async Task ReadErr()
        {
            while (await p.StandardError.ReadLineAsync().ConfigureAwait(false) is string line)
            {
                errors.Enqueue(line);
                if (errors.Count > 350) errors.Dequeue();
            }
        }
        await Task.WhenAll(ReadOut(), ReadErr(), p.WaitForExitAsync()).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        var err = string.Join(Environment.NewLine, errors);
        if (p.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} retornou erro {p.ExitCode}:\n{err}");
        return (stdout.ToString(), err);
    }
    public async Task<MediaInfo> ProbeAsync(string file, CancellationToken ct)
    {
        var r = await RunAsync(ffprobe, new[] { "-v", "error", "-show_streams", "-show_format", "-of", "json", file }, ct);
        using var doc = JsonDocument.Parse(r.Output);
        var streams = new List<MediaStream>();
        var root = doc.RootElement;
        double duration = root.TryGetProperty("format", out var format) ? Num(format, "duration") : 0;
        foreach (var s in root.GetProperty("streams").EnumerateArray())
        {
            string disp = "0"; bool def = false;
            if (s.TryGetProperty("disposition", out var d))
            {
                var active = d.EnumerateObject().Where(x => x.Value.ToString() == "1").Select(x => x.Name).ToArray();
                if (active.Length > 0) disp = string.Join("+", active);
                def = active.Contains("default");
            }
            streams.Add(new((int)Num(s,"index"), Str(s,"codec_type"), Str(s,"codec_name"), (int)Num(s,"channels"), disp, def, Num(s,"start_time"), (int)Num(s,"sample_rate",48000)));
            if (!root.TryGetProperty("format", out var f) || Num(f,"duration")<=0) duration = Math.Max(duration, Num(s,"duration"));
        }
        if (!streams.Any(s => s.Type == "video" && !s.Disposition.Split('+').Contains("attached_pic")))
            throw new InvalidOperationException("O arquivo não possui vídeo.");
        if (!streams.Any(s => s.Type == "audio")) throw new InvalidOperationException("O vídeo não possui áudio.");
        return new(duration, streams);
    }
    private static List<MediaStream> SelectAudio(MediaInfo info, Options opt)
    {
        var audio = info.Streams.Where(s => s.Type == "audio").ToList();
        return opt.AllAudio ? audio : new() { audio.FirstOrDefault(s => s.Default) ?? audio[0] };
    }
    // Float pipeline retains headroom during analysis, including signals above 0 dBFS.
    private const string Float = "aformat=sample_fmts=fltp";
    private const string Compression = "acompressor=threshold=0.1:ratio=3:attack=10:release=150:knee=2.5:makeup=1:detection=rms:link=maximum";
    private static string Limiter(double target) => $"alimiter=limit={N(Math.Pow(10,target/20))}:attack=5:release=80:level=0:latency=1";
    private static string ChannelPrefix(Options opt) => opt.Stereo ? Float + ",aformat=channel_layouts=stereo" : Float;
    private static string Prefix(Options opt, MediaStream stream)
    {
        string prefix = ChannelPrefix(opt);
        if (opt.Mode is AudioMode.Compressor or AudioMode.Full) return prefix + "," + Compression;
        if (opt.Mode != AudioMode.Custom) return prefix;
        var c = opt.Compressor;
        string parameters = $"threshold={N(Math.Pow(10,c.Threshold/20))}:ratio={N(c.Ratio)}:attack={N(c.Attack)}:release={N(c.Release)}:knee={N(Math.Pow(10,c.Knee/20))}:makeup={N(Math.Pow(10,c.Makeup/20))}:detection=peak:link=maximum";
        int sampleRate = stream.SampleRate > 0 ? stream.SampleRate : 48000;
        int samples = (int)Math.Round(c.Lookahead * sampleRate / 1000);
        if (samples <= 0) return prefix + ",acompressor=" + parameters;
        // Advance only the detector; keep the main signal and its timestamps unchanged.
        return prefix + $",asplit=2[main][det];[det]atrim=start_sample={samples},asetpts=PTS-{samples}/{sampleRate}/TB,apad=pad_len={samples}[sc];[main][sc]sidechaincompress=" + parameters;
    }
    private static List<string> BaseArgs() => new() { "-hide_banner", "-nostdin", "-nostats", "-progress", "pipe:1" };
    private async Task<double> MeasureAsync(string file, MediaStream stream, string prefix, CancellationToken ct, Action<double> progress)
    {
        var a = BaseArgs();
        a.AddRange(new[] { "-i", file, "-map", $"0:{stream.Index}", "-af", prefix + ",astats=metadata=0:reset=0:measure_perchannel=none:measure_overall=Peak_level", "-f", "null", "-" });
        var r = await RunAsync(ffmpeg, a, ct, progress);
        var matches = Regex.Matches(r.Error, @"Peak level dB:\s*(?<p>[-+]?inf|[-+]?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
        if (matches.Count == 0) throw new InvalidOperationException("FFmpeg não informou os picos do áudio. Use uma versão recente.");
        var token = matches[matches.Count - 1].Groups["p"].Value;
        if (token.Equals("-inf", StringComparison.OrdinalIgnoreCase)) return double.NegativeInfinity;
        if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double peak) || !double.IsFinite(peak))
            throw new InvalidOperationException("Pico de áudio inválido.");
        return peak;
    }
    private async Task<List<AudioPlan>> PlanAsync(string file, MediaInfo info, Options opt, CancellationToken ct, Action<double> progress)
    {
        var selected = SelectAudio(info,opt);
        var plans = new List<AudioPlan>();
        // Conservative AAC headroom, since lossy encoding can introduce new peaks.
        double target = opt.Aac ? Math.Min(opt.Peak,-2) : opt.Peak;
        for (int i = 0; i < selected.Count; i++)
        {
            var s = selected[i]; int index = i;
            log($"Analisando faixa de áudio {s.Index} ({s.Codec}, {s.Channels} canais)...");
            var prefix = Prefix(opt, s);
            if (opt.Mode == AudioMode.ManualLimiter || (opt.Mode == AudioMode.Custom && !opt.Compressor.Normalize))
            {
                double requested = opt.Mode == AudioMode.ManualLimiter ? opt.Gain : 0;
                string direct = prefix + $",volume={N(requested)}dB," + Limiter(target);
                log(opt.Mode == AudioMode.Custom
                    ? $"Compressor personalizado: limiar {N(opt.Compressor.Threshold)} dB, make-up {N(opt.Compressor.Makeup)} dB, lookahead {N(opt.Compressor.Lookahead)} ms; sem normalização de pico; limitador ativo."
                    : $"Ganho manual {N(requested)} dB + limitador (sem reduzir o ganho global por causa de um único pico).");
                plans.Add(new(s, direct, requested));
                progress((i+1.0)/selected.Count);
                continue;
            }
            double peak = await MeasureAsync(file, s, prefix, ct,
                sec => progress((index + Fraction(sec, info.Duration)) / selected.Count));
            double gain = double.IsNegativeInfinity(peak) ? 0 : target - peak;
            if (opt.Mode == AudioMode.Manual) gain = Math.Min(opt.Gain, gain);
                        // Avoid runaway gain on near-silent tracks.
            gain = Math.Min(30, gain);
            string filter = prefix + $",volume={N(gain)}dB";
            if (opt.Mode is AudioMode.Full or AudioMode.Custom) filter += "," + Limiter(target);
            log($"Faixa {s.Index}: pico {(double.IsNegativeInfinity(peak) ? "silêncio" : N(peak) + " dBFS")}; ganho aplicado {N(gain)} dB.");
            if (opt.Mode == AudioMode.Manual && gain < opt.Gain - 0.01) log("Ganho limitado automaticamente para evitar saturação.");
            if (gain < 0) log("O áudio foi atenuado para respeitar o teto de pico.");
            plans.Add(new(s,filter,gain));
            progress((i+1.0)/selected.Count);
        }
        return plans;
    }
    private async Task<double?> LoudnessAsync(string file, int streamIndex, CancellationToken ct, Action<double> progress)
    {
        var a = BaseArgs();
        a.AddRange(new[] { "-i",file,"-map",$"0:{streamIndex}","-af","ebur128=framelog=verbose","-f","null","-" });
        var r = await RunAsync(ffmpeg,a,ct,progress);
        var m = Regex.Matches(r.Error, @"I:\s*(-?\d+(?:\.\d+)?)\s+LUFS");
        if (m.Count == 0 || !double.TryParse(m[m.Count-1].Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var v) || v <= -70) return null;
        return v;
    }
    private static string Lufs(double? v) => v.HasValue ? N(v.Value)+" LUFS" : "indisponível (silêncio, curto ou abaixo do limiar)";
    private static double Fraction(double sec, double duration) => duration > 0 ? Math.Clamp(sec/duration, 0, 0.999) : 0;
    public static string UniqueOutput(string file, string folder)
    {
        string stem = Path.GetFileNameWithoutExtension(file) + " - Audio Melhorado";
        string output = Path.Combine(folder, stem + ".mkv");
        for (int i = 2; File.Exists(output) || Directory.Exists(output); i++)
            output = Path.Combine(folder, $"{stem} ({i}).mkv");
        return output;
    }
    public async Task<string> ProcessAsync(string file, string folder, Options opt, CancellationToken ct, Action<double> progress)
    {
        var info = await ProbeAsync(file,ct);
        var plans = await PlanAsync(file,info,opt,ct,x=>progress(x*0.30));
        var originalLufs = new Dictionary<int,double?>();
        if (opt.CompareLufs)
        {
            for (int i=0;i<plans.Count;i++)
            {
                int j=i;
                var stream=plans[i].Stream;
                log($"Medindo LUFS integrado original da faixa {stream.Index}...");
                originalLufs[stream.Index]=await LoudnessAsync(file,stream.Index,ct,sec=>progress(0.30+0.15*(j+Fraction(sec,info.Duration))/plans.Count));
            }
        }
        progress(0.45);
        string output = UniqueOutput(file,folder);
        string temp = Path.Combine(folder, ".vae-" + Guid.NewGuid().ToString("N") + ".mkv");
        try
        {
            var a = BaseArgs();
            a.AddRange(new[] { "-n", "-i", file });
            var mapped = info.Streams.Where(s => s.Type is "video" or "audio" or "attachment" || (s.Type == "subtitle" && opt.Subtitles)).ToList();
            foreach (var s in info.Streams.Except(mapped))
                log($"Faixa {s.Index} ({s.Type}/{s.Codec}) não será incluída.");
            foreach (var s in mapped) a.AddRange(new[] { "-map", $"0:{s.Index}" });
            a.AddRange(new[] { "-map_metadata", "0", "-map_chapters", "0", "-c", "copy" });
            int ai=0, si=0;
            for (int i=0;i<mapped.Count;i++)
            {
                var s=mapped[i];
                a.AddRange(new[] { $"-disposition:{i}", s.Disposition });
                if (s.Type=="audio")
                {
                    var plan=plans.FirstOrDefault(p=>p.Stream.Index==s.Index);
                    if (plan!=null)
                    {
                        bool aac=opt.Aac && (opt.Stereo || s.Channels<=8);
                        a.AddRange(new[] { $"-filter:a:{ai}", plan.Filter, $"-c:a:{ai}", aac ? "aac" : "flac" });
                        if (aac) a.AddRange(new[] { $"-b:a:{ai}", opt.Stereo || s.Channels<=2 ? "320k" : "512k" });
                        else a.AddRange(new[] { $"-sample_fmt:a:{ai}", "s32", $"-bits_per_raw_sample:a:{ai}", "24" });
                    }
                    ai++;
                }
                if (s.Type=="subtitle")
                {
                    if (s.Codec is "mov_text" or "text" or "webvtt") a.AddRange(new[] { $"-c:s:{si}", "srt" });
                    si++;
                }
            }
            a.AddRange(new[] { "-f","matroska",temp });
            log("Gerando MKV: vídeo copiado sem recodificação...");
            await RunAsync(ffmpeg,a,ct,sec=>progress(0.45+0.35*Fraction(sec,info.Duration)));
            if (opt.Aac || opt.CompareLufs)
            {
                var resultInfo=await ProbeAsync(temp,ct);
                var resultAudio=resultInfo.Streams.Where(s=>s.Type=="audio").ToList();
                var encoded = mapped.Where(s=>s.Type=="audio").Select((s,i)=>(Stream:s, Output:resultAudio[i]))
                    .Where(x=>plans.Any(p=>p.Stream.Index==x.Stream.Index))
                    .ToList();
                for (int j=0;j<encoded.Count;j++)
                {
                    var x=encoded[j]; int k=j;
                    if (opt.CompareLufs)
                    {
                        double? before = originalLufs[x.Stream.Index];
                        double? after = await LoudnessAsync(temp,x.Output.Index,ct,sec=>progress(0.8+0.2*(k+0.5*Fraction(sec,info.Duration))/encoded.Count));
                        string delta = before.HasValue && after.HasValue ? $"; diferença {N(after.Value-before.Value)} LU" : "";
                        log($"Faixa {x.Stream.Index}: {x.Stream.Channels} → {x.Output.Channels} canais; original {Lufs(before)}; saída {Lufs(after)}{delta}.");
                    }
                    if (!opt.Aac || (!opt.Stereo && x.Stream.Channels>8)) { progress(0.8+0.2*(k+1.0)/encoded.Count); continue; }
                    log("Verificando pico após a codificação AAC...");
                    double finalPeak=await MeasureAsync(temp,x.Output,Float,ct,
                        sec=>progress(0.8+0.2*(k+0.5+0.5*Fraction(sec,info.Duration))/encoded.Count));
                    log($"Pico AAC decodificado: {N(finalPeak)} dBFS.");
                    if (finalPeak>=-0.01)
                        throw new InvalidOperationException("AAC atingiu o limite digital após a codificação. Escolha FLAC ou reduza o teto de pico. Nenhum arquivo final foi criado.");
                    if (finalPeak>opt.Peak) log("Aviso: AAC ultrapassou o teto solicitado, mas não atingiu 0 dBFS. FLAC mantém o teto com maior precisão.");
                }
            }
            ct.ThrowIfCancellationRequested();
            // Never overwrite an existing output, including one created concurrently.
            File.Move(temp,output);
            progress(1);
            return output;
        }
        finally { try { if (File.Exists(temp)) File.Delete(temp); } catch { } }
    }
    public async Task<string> PreviewAsync(string file, Options opt, double start, CancellationToken ct, Action<double> progress, bool original = false)
    {
        var info = await ProbeAsync(file,ct);
        if (info.Duration>0 && start>=info.Duration) throw new InvalidOperationException("O início da prévia está após o fim do vídeo.");
        var plan = original
            ? new AudioPlan(SelectAudio(info,opt with { AllAudio=false })[0],Float,0)
            : (await PlanAsync(file,info,opt with { AllAudio=false },ct,x=>progress(x*0.65)))[0];
        string dir = Path.Combine(Path.GetTempPath(),"VideoAudioEnhancer_1.1");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"Previa-{Guid.NewGuid():N}.wav");
        try
        {
            var a=BaseArgs();
            // Apply the filter before output seeking, matching full-file compressor state.
            a.AddRange(new[] { "-n", "-i", file, "-map", $"0:{plan.Stream.Index}", "-af", plan.Filter, "-ss", N(start), "-t", "30", "-c:a", "pcm_s24le", path });
            await RunAsync(ffmpeg,a,ct,sec=>progress(0.65+0.25*Fraction(sec,30)));
            if (opt.CompareLufs)
            {
                var lufs = await LoudnessAsync(path,0,ct,sec=>progress(0.90+0.10*Fraction(sec,30)));
                log($"Prévia {(original ? "original" : "modificada")}: {Lufs(lufs)} (trecho de até 30 s; WAV).");
            }
            ct.ThrowIfCancellationRequested();
            progress(1);
            return path;
        }
        catch { try { File.Delete(path); } catch { } throw; }
    }
}
