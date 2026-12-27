using System.Drawing;
namespace VideoAudioEnhancer;

internal sealed class CompressorDialog : Form
{
    private static NumericUpDown Number(double value, decimal min, decimal max, decimal step=0.1M) =>
        new() { Minimum=min,Maximum=max,DecimalPlaces=2,Increment=step,Value=Math.Clamp((decimal)value,min,max),Width=105 };
    private readonly NumericUpDown threshold, makeup, knee, ratio, lookahead, attack, release;
    private readonly CheckBox normalize;
    public CompressorSettings Settings => new((double)threshold.Value,(double)makeup.Value,(double)knee.Value,
        (double)ratio.Value,(double)lookahead.Value,(double)attack.Value,(double)release.Value,normalize.Checked);
    public CompressorDialog(CompressorSettings value)
    {
        Text="Compressor personalizado – Modo Audacity";
        StartPosition=FormStartPosition.CenterParent; ClientSize=new Size(530,425);
        MinimumSize=new Size(480,440); Font=new Font("Segoe UI",10); AutoScaleMode=AutoScaleMode.Font;
        threshold=Number(value.Threshold,-60,0); makeup=Number(value.Makeup,0,36);
        knee=Number(value.Knee,0,18); ratio=Number(value.Ratio,1,20);
        lookahead=Number(value.Lookahead,0,20); attack=Number(value.Attack,0.01M,2000);
        release=Number(value.Release,0.01M,9000);
        normalize=new CheckBox { Text="Normalizar pico depois do compressor (opcional)",Checked=value.Normalize,AutoSize=true };
        var root=new TableLayoutPanel { Dock=DockStyle.Fill,ColumnCount=2,AutoScroll=true,Padding=new Padding(16) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,72)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,28));
        void Add(string text,Control num) { int r=root.RowCount++; root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.Controls.Add(new Label {Text=text,AutoSize=true,Margin=new Padding(3,7,3,3)},0,r); root.Controls.Add(num,1,r); }
        void Wide(Control c) { int r=root.RowCount++; root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); root.Controls.Add(c,0,r); root.SetColumnSpan(c,2); }
        Add("Limite / Threshold (dBFS)",threshold); Add("Ganho make-up (dB)",makeup); Add("Largura do joelho / Knee (dB)",knee);
        Add("Proporção / Ratio (x:1)",ratio); Add("Lookahead (ms)",lookahead); Add("Ataque (ms)",attack); Add("Lançamento / Release (ms)",release);
        Wide(normalize);
        Wide(new Label { Text="Aproximação FFmpeg: detector antecipado, pico máximo entre canais. Limitador final sempre ativo. A curva e a suavização podem diferir do Audacity.",AutoSize=true,MaximumSize=new Size(475,0),ForeColor=Color.DimGray });
        var preset=new Button { Text="Restaurar Audacity",AutoSize=true };
        preset.Click+=(_,_)=>{ threshold.Value=-20;makeup.Value=4;knee.Value=5;ratio.Value=10;lookahead.Value=1;attack.Value=10;release.Value=150;normalize.Checked=false; };
        var ok=new Button {Text="Aplicar",DialogResult=DialogResult.OK,AutoSize=true};
        var cancel=new Button {Text="Cancelar",DialogResult=DialogResult.Cancel,AutoSize=true};
        var buttons=new FlowLayoutPanel { AutoSize=true,Dock=DockStyle.Fill }; buttons.Controls.AddRange(new Control[]{preset,ok,cancel});
        Wide(buttons); AcceptButton=ok;CancelButton=cancel;Controls.Add(root);
    }
}
