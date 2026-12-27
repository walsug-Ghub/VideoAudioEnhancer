using System.Diagnostics;
using System.Drawing;

namespace VideoAudioEnhancer;

public sealed class Form1 : Form
{
    private readonly ListBox files = new() { SelectionMode = SelectionMode.MultiExtended, Dock = DockStyle.Fill, HorizontalScrollbar = true };
    private readonly TextBox destination = new() { Dock = DockStyle.Fill, PlaceholderText = "Vazio = pasta do vídeo original" };
    private readonly ComboBox mode = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly NumericUpDown gain = new() { Minimum = 0, Maximum = 30, DecimalPlaces = 1, Increment = 0.5M, Value = 5, Width = 82 };
    private readonly NumericUpDown peak = new() { Minimum = -12, Maximum = -0.5M, DecimalPlaces = 1, Increment = 0.5M, Value = -1, Width = 82 };
    private readonly NumericUpDown previewStart = new() { Minimum = 0, Maximum = 86400, Width = 90 };
    private readonly CheckBox allAudio = new() { Text = "Tratar todas as faixas de áudio", AutoSize = true };
    private readonly CheckBox subtitles = new() { Text = "Preservar legendas incorporadas", Checked = true, AutoSize = true };
    private readonly CheckBox stereo = new() { Text="Converter faixas tratadas para estéreo (2 canais)", AutoSize=true };
    private readonly CheckBox compareLufs = new() { Text="Medir LUFS antes e depois", Checked=true, AutoSize=true };
    private readonly Button customButton=MakeButton("Configurar compressor…"), audacityPreset=MakeButton("Usar predefinição Audacity");
    private readonly Button originalPreview=MakeButton("Ouvir original (30 s)");
    private CompressorSettings compressor=new();
    private readonly ComboBox audioCodec = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 250 };
    private readonly Label toolStatus = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(850, 0) };
    private readonly Label modeHelp = new() { AutoSize = true, MaximumSize = new Size(800,0), ForeColor = Color.DimGray };
    private readonly Label status = new() { AutoSize = true, Text = "Aguardando arquivos." };
    private readonly ProgressBar progress = new() { Dock = DockStyle.Fill, Maximum = 1000 };
    private readonly TextBox log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, BackColor = Color.White };
    private readonly Button start = MakeButton("Processar vídeos", true), preview = MakeButton("Ouvir prévia (30 s)"), cancel = MakeButton("Cancelar"), openOutput = MakeButton("Abrir pasta de saída");
    private readonly List<Control> busyControls = new();
    private (string Ffmpeg, string Ffprobe)? tools;
    private CancellationTokenSource? cts;
    private string? lastOutput;
    private bool closeRequested;
    private readonly List<string> previews = new();

    public Form1()
    {
        Text = "Video Audio Enhancer 1.1";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1020, 870);
        MinimumSize = new Size(800, 700);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245,248,251);
        AllowDrop = true;
        BuildLayout();
        mode.Items.AddRange(new object[] { "Somente amplificar (ganho manual)", "Amplificar automaticamente", "Compressor + normalizar", "Normalizar pico", "Compressor + normalizar + limitador", "Amplificar + limitador (ganho manual)", "Compressor personalizado – Modo Audacity" });
        mode.SelectedIndex = 0;
        audioCodec.Items.AddRange(new object[] { "FLAC – sem perdas (recomendado)", "AAC – arquivo menor" });
        audioCodec.SelectedIndex = 0;
        mode.SelectedIndexChanged += (_,_) => UpdateMode();
        start.Click += async (_,_) => await ProcessBatchAsync();
        preview.Text="Ouvir modificado (30 s)";
        preview.Click += async (_,_) => await PreviewAsync(false);
        originalPreview.Click += async (_,_) => await PreviewAsync(true);
        customButton.Click += (_,_) => {
            using var dialog=new CompressorDialog(compressor);
            if(dialog.ShowDialog(this)==DialogResult.OK) { compressor=dialog.Settings; UpdateMode(); SavePreferences(); }
        };
        audacityPreset.Click += (_,_) => {
            compressor=new(); mode.SelectedIndex=6; stereo.Checked=true; peak.Value=-1;
            UpdateMode(); SavePreferences();
        };
        cancel.Click += (_,_) => { cts?.Cancel(); status.Text = "Cancelando..."; cancel.Enabled = false; };
        openOutput.Click += (_,_) => OpenFolder();
        DragEnter += (_,e) => { if (cts==null && e.Data?.GetDataPresent(DataFormats.FileDrop)==true) e.Effect=DragDropEffects.Copy; };
        DragDrop += (_,e) => { if (cts==null && e.Data?.GetData(DataFormats.FileDrop) is string[] names) AddFiles(names); };
        FormClosing += (_,e) => {
            if (cts!=null) {
                e.Cancel=true;
                if (MessageBox.Show("Cancelar o trabalho e fechar o aplicativo?",Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question)==DialogResult.Yes) { closeRequested=true; cts.Cancel(); }
            } else SavePreferences();
        };
        FormClosed += (_,_) => { foreach (var p in previews) try { File.Delete(p); } catch { } };
        cancel.Enabled = false;
        UpdateMode();
        LoadPreferences();
        tools ??= AudioProcessor.FindTools();
        UpdateTools(); UpdateMode();
    }
    private static Button MakeButton(string text, bool primary=false)
    {
        var b=new Button { Text=text, AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink, Height=34, Padding=new Padding(8,3,8,3), Margin=new Padding(0,2,8,2), FlatStyle=FlatStyle.Flat };
        b.FlatAppearance.BorderColor=Color.FromArgb(190,203,215);
        b.BackColor=primary?Color.FromArgb(23,91,157):Color.White;
        b.ForeColor=primary?Color.White:Color.FromArgb(28,48,67);
        return b;
    }
    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var p=new FlowLayoutPanel { AutoSize=true, AutoSizeMode=AutoSizeMode.GrowAndShrink, Dock=DockStyle.Fill, WrapContents=true, Margin=new Padding(0), Padding=new Padding(0) };
        p.Controls.AddRange(controls); return p;
    }
    private static Label LabelOf(string t) => new() { Text=t, AutoSize=true, Margin=new Padding(0,8,8,4), ForeColor=Color.FromArgb(35,55,73) };
    private static Label Heading(string t) => new() { Text=t, AutoSize=true, Font=new Font("Segoe UI Semibold",11), Margin=new Padding(0,9,0,2), ForeColor=Color.FromArgb(23,61,93) };
    private void BuildLayout()
    {
        var root=new TableLayoutPanel { Dock=DockStyle.Fill, ColumnCount=1, RowCount=0, Padding=new Padding(18,12,18,12), AutoScroll=true };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        void Add(Control c, SizeType type=SizeType.AutoSize, float height=0) {
            int r=root.RowCount++; root.RowStyles.Add(new RowStyle(type,height)); root.Controls.Add(c,0,r);
        }
        var title=new Label { Text="Video Audio Enhancer", Font=new Font("Segoe UI Semibold",22), AutoSize=true, ForeColor=Color.FromArgb(23,61,93) };
        Add(title);
        Add(new Label { Text="Amplifique o áudio sem recodificar o vídeo • Saída MKV • Originais preservados", AutoSize=true, ForeColor=Color.DimGray });
        var locate=MakeButton("Localizar FFmpeg");
        locate.Click += (_,_) => LocateTools();
        Add(Flow(locate,toolStatus));
        Add(Heading("1. Vídeos de origem"));
        var add=MakeButton("Adicionar vídeos…");
        var remove=MakeButton("Remover selecionados");
        var clear=MakeButton("Limpar lista");
        add.Click += (_,_) => { using var d=new OpenFileDialog { Multiselect=true, Filter="Vídeos|*.mkv;*.mp4;*.avi;*.mov;*.m4v;*.webm;*.ts;*.m2ts;*.wmv;*.mpg;*.mpeg|Todos os arquivos|*.*" }; if(d.ShowDialog(this)==DialogResult.OK) AddFiles(d.FileNames); };
        remove.Click += (_,_) => { foreach(var obj in files.SelectedItems.Cast<object>().ToArray()) files.Items.Remove(obj); };
        clear.Click += (_,_) => files.Items.Clear();
        Add(Flow(add,remove,clear));
        files.MinimumSize=new Size(0,90); Add(files,SizeType.Percent,40);
        var pick=MakeButton("Pasta de destino…");
        pick.Click += (_,_) => { using var d=new FolderBrowserDialog(); if(d.ShowDialog(this)==DialogResult.OK) destination.Text=d.SelectedPath; };
        var dest=new TableLayoutPanel { Dock=DockStyle.Fill,AutoSize=true,ColumnCount=2,Margin=new Padding(0,5,0,0) };
        dest.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); dest.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        dest.Controls.Add(pick,0,0); dest.Controls.Add(destination,1,0);
        Add(dest);
        Add(Heading("2. Tratamento de áudio"));
        Add(mode); Add(modeHelp);
        Add(Flow(LabelOf("Amplificação (dB):"),gain,LabelOf("Teto de pico (dBFS):"),peak,LabelOf("Áudio de saída:"),audioCodec));
        Add(Flow(allAudio,subtitles));
        Add(Flow(stereo,compareLufs));
        Add(Flow(customButton,audacityPreset));
        Add(new Label { Text="Sem marcar todas as faixas, apenas a faixa padrão (ou a primeira) é alterada; as demais são copiadas.",AutoSize=true,ForeColor=Color.DimGray,MaximumSize=new Size(800,0) });
        Add(Heading("3. Prévia e processamento"));
        Add(Flow(LabelOf("Início da prévia (segundos):"),previewStart,originalPreview,preview,start,cancel,openOutput));
        Add(progress,SizeType.Absolute,18);
        Add(status);
        Add(Heading("Registro de atividades"));
        log.MinimumSize=new Size(0,145); Add(log,SizeType.Percent,60);
        Controls.Add(root);
        busyControls.AddRange(new Control[] { files,add,remove,clear,pick,destination,mode,gain,peak,audioCodec,allAudio,subtitles,previewStart,preview,start,locate,stereo,compareLufs,customButton,audacityPreset,originalPreview });
    }
    private void UpdateMode()
    {
        gain.Enabled=cts==null&&(mode.SelectedIndex==0 || mode.SelectedIndex==5);
        customButton.Enabled=cts==null&&mode.SelectedIndex==6;
        modeHelp.Text=mode.SelectedIndex switch {
            0=>"Ganho fixo solicitado, reduzido se necessário para respeitar o teto de pico.",
            1=>"Calcula o ganho pelo maior pico de cada faixa (até +30 dB).",
            2=>"Reduz diferenças entre volumes e ajusta os picos (3:1, limiar -20 dBFS).",
            3=>"Ajusta os picos ao teto configurado, sem compressão dinâmica.",
            4=>"Comprime, normaliza e protege os picos com limitador.",
            5=>"Aplica o ganho solicitado e controla somente os picos com limitador.",
            6=>$"Limiar {compressor.Threshold:0.##} dB • make-up {compressor.Makeup:0.##} dB • {compressor.Ratio:0.##}:1 • lookahead {compressor.Lookahead:0.##} ms • normalização {(compressor.Normalize?"ativada":"desativada")}.",
            _=>"" };
    }
    private void UpdateTools()
    {
        toolStatus.Text=tools is null?"FFmpeg e FFprobe não localizados. Selecione a pasta bin.":"FFmpeg localizado: "+Path.GetDirectoryName(tools.Value.Ffmpeg);
        toolStatus.ForeColor=tools is null?Color.Firebrick:Color.SeaGreen;
    }
    private void LocateTools()
    {
        using var d=new FolderBrowserDialog { Description="Escolha a pasta que contém ffmpeg.exe e ffprobe.exe" };
        if(d.ShowDialog(this)!=DialogResult.OK) return;
        var found=AudioProcessor.FindTools(d.SelectedPath);
        if(found==null) { MessageBox.Show("Não encontrei os dois executáveis na pasta selecionada.",Text,MessageBoxButtons.OK,MessageBoxIcon.Warning); return; }
        tools=found; UpdateTools();
    }
    private void AddFiles(IEnumerable<string> names)
    {
        foreach(var name in names)
        {
            if(!File.Exists(name)) continue;
            var p=Path.GetFullPath(name);
            if(!files.Items.Cast<string>().Contains(p,StringComparer.OrdinalIgnoreCase)) files.Items.Add(p);
        }
        if(files.Items.Count>0 && files.SelectedIndex<0) files.SelectedIndex=0;
        status.Text=$"{files.Items.Count} vídeo(s) na lista.";
    }
    private bool Ready()
    {
        if(files.Items.Count==0) { MessageBox.Show("Adicione pelo menos um vídeo.",Text); return false; }
        if(tools==null) LocateTools();
        return tools!=null;
    }
    private Options GetOptions() => new((AudioMode)mode.SelectedIndex,(double)gain.Value,(double)peak.Value,allAudio.Checked,subtitles.Checked,audioCodec.SelectedIndex==1,stereo.Checked,compareLufs.Checked,compressor);
    private void Ui(Action action)
    {
        if (IsDisposed) return;
        if(InvokeRequired) { try { BeginInvoke(action); } catch(InvalidOperationException) { } }
        else action();
    }
    private void AddLog(string message) => Ui(()=>log.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}"));
    private void SetProgress(double amount) => Ui(()=>progress.Value=Math.Clamp((int)Math.Round(amount*1000),0,1000));
    private void SetBusy(bool busy)
    {
        foreach(var c in busyControls) c.Enabled=!busy;
        cancel.Enabled=busy;
        if(!busy) UpdateMode();
    }
    private void Finish()
    {
        cts?.Dispose(); cts=null; SetBusy(false);
        if(closeRequested) Close();
    }
    private async Task ProcessBatchAsync()
    {
        if(cts!=null || !Ready()) return;
        string[] queue=files.Items.Cast<string>().ToArray();
        SavePreferences(); var opt=GetOptions(); var dest=destination.Text.Trim();
        if(dest.Length>0 && !Directory.Exists(dest)) { MessageBox.Show("Escolha uma pasta de destino existente.",Text); return; }
        var t=tools!.Value;
        var processor=new AudioProcessor(t.Ffmpeg,t.Ffprobe,AddLog);
        cts=new CancellationTokenSource(); var token=cts.Token;
        SetBusy(true); SetProgress(0);
        int success=0, failed=0;
        try
        {
            for(int i=0;i<queue.Length;i++)
            {
                token.ThrowIfCancellationRequested();
                int index=i; string file=queue[i];
                status.Text=$"Processando {i+1}/{queue.Length}: {Path.GetFileName(file)}";
                AddLog("Arquivo: "+file);
                try
                {
                    lastOutput=await processor.ProcessAsync(file,dest.Length>0?dest:Path.GetDirectoryName(file)!,opt,token,x=>SetProgress((index+x)/queue.Length));
                    success++; AddLog("Concluído: "+lastOutput);
                }
                catch(OperationCanceledException) { throw; }
                catch(Exception ex) { failed++; AddLog("ERRO: "+ex.Message); }
                SetProgress((i+1.0)/queue.Length);
            }
            status.Text=$"Finalizado: {success} processado(s), {failed} erro(s).";
            MessageBox.Show(status.Text,Text,MessageBoxButtons.OK,failed>0?MessageBoxIcon.Warning:MessageBoxIcon.Information);
        }
        catch(OperationCanceledException) { status.Text=$"Cancelado. {success} concluído(s), {failed} erro(s)."; AddLog(status.Text); }
        finally { Finish(); }
    }
    private async Task PreviewAsync(bool original)
    {
        if(cts!=null || !Ready()) return;
        string file=(files.SelectedItem??files.Items[0])!.ToString()!;
        SavePreferences(); var opt=GetOptions(); var t=tools!.Value;
        cts=new CancellationTokenSource(); var token=cts.Token;
        SetBusy(true); SetProgress(0); status.Text="Preparando prévia da faixa padrão...";
        try
        {
            var p=await new AudioProcessor(t.Ffmpeg,t.Ffprobe,AddLog).PreviewAsync(file,opt,(double)previewStart.Value,token,SetProgress,original);
            previews.Add(p);
            Process.Start(new ProcessStartInfo(p){UseShellExecute=true});
            status.Text="Prévia aberta no reprodutor padrão do Windows.";
            AddLog(status.Text);
        }
        catch(OperationCanceledException) { status.Text="Prévia cancelada."; }
        catch(Exception ex) { status.Text="Erro na prévia."; AddLog(ex.Message); MessageBox.Show(ex.Message,Text); }
        finally { Finish(); }
    }
    private void LoadPreferences()
    {
        var p=Preferences.Load();
        mode.SelectedIndex=Math.Clamp(p.Mode,0,6);
        gain.Value=Math.Clamp(p.Gain,gain.Minimum,gain.Maximum);
        peak.Value=Math.Clamp(p.Peak,peak.Minimum,peak.Maximum);
        allAudio.Checked=p.AllAudio; subtitles.Checked=p.Subtitles;
        audioCodec.SelectedIndex=Math.Clamp(p.Codec,0,1);
        stereo.Checked=p.Stereo; compareLufs.Checked=p.CompareLufs;
        previewStart.Value=Math.Clamp(p.PreviewStart,previewStart.Minimum,previewStart.Maximum);
        destination.Text=p.Destination??"";
        if(p.Compressor is { } c && c.Threshold>=-60 && c.Threshold<=0 && c.Makeup>=0 && c.Makeup<=36 &&
            c.Knee>=0 && c.Knee<=18 && c.Ratio>=1 && c.Ratio<=20 && c.Lookahead>=0 && c.Lookahead<=20 &&
            c.Attack>=0.01 && c.Attack<=2000 && c.Release>=0.01 && c.Release<=9000) compressor=c;
        if(!string.IsNullOrWhiteSpace(p.FfmpegFolder)) tools=AudioProcessor.FindTools(p.FfmpegFolder);
    }
    private void SavePreferences()
    {
        try { new Preferences(mode.SelectedIndex,gain.Value,peak.Value,allAudio.Checked,subtitles.Checked,
            audioCodec.SelectedIndex,stereo.Checked,compareLufs.Checked,previewStart.Value,destination.Text,
            tools is null?null:Path.GetDirectoryName(tools.Value.Ffmpeg),compressor).Save(); }
        catch(Exception ex) { if(!IsDisposed) AddLog("Não foi possível salvar configurações: "+ex.Message); }
    }
    private void OpenFolder()
    {
        string? folder=lastOutput!=null?Path.GetDirectoryName(lastOutput):destination.Text.Trim();
        if(string.IsNullOrWhiteSpace(folder) && files.Items.Count>0) folder=Path.GetDirectoryName(files.Items[0].ToString());
        if(string.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder)) { MessageBox.Show("Não há pasta de saída disponível.",Text); return; }
        try { Process.Start(new ProcessStartInfo(folder){UseShellExecute=true}); }
        catch(Exception ex) { MessageBox.Show(ex.Message,Text); }
    }
}
