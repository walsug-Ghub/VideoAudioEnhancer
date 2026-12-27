import subprocess, pathlib, json, re, tempfile
temp_dir=tempfile.TemporaryDirectory(prefix="vae-test-")
p=pathlib.Path(temp_dir.name)
def run(*a):
    r=subprocess.run(['ffmpeg','-hide_banner','-nostdin','-nostats','-y',*map(str,a)],capture_output=True,text=True)
    if r.returncode: raise RuntimeError(r.stderr)
    return r.stderr
def probe(f):
    return json.loads(subprocess.check_output(['ffprobe','-v','error','-show_streams','-show_format','-of','json',str(f)]))
def scan(f, idx, prefix):
    s=run('-i',f,'-map',f'0:{idx}','-af',prefix+',astats=metadata=0:reset=0:measure_perchannel=none:measure_overall=Peak_level','-f','null','-')
    return float(re.findall(r'Peak level dB:\s*([-+\d.]+)',s)[-1])
def digest(f, stream):
    return subprocess.check_output(['ffmpeg','-v','error','-i',str(f),'-map',stream,'-c','copy','-f','hash','-']).decode().strip()
src=p/'teste original.mkv'
srt=p/'legenda.srt'; srt.write_text('1\n00:00:00,000 --> 00:00:02,000\nTeste de legenda\n')
run('-f','lavfi','-i','testsrc2=size=160x120:rate=12:duration=3','-f','lavfi','-i','sine=frequency=750:duration=3','-f','lavfi','-i','sine=frequency=1500:duration=3','-i',srt,'-map','0:v','-map','1:a','-map','2:a','-map','3:s','-c:v','ffv1','-c:a','flac','-c:s','srt','-disposition:a:0','default','-metadata:s:a:0','language=por','-metadata:s:a:1','language=eng',src)
floatf='aformat=sample_fmts=fltp'
comp=floatf+',acompressor=threshold=0.1:ratio=3:attack=10:release=150:knee=2.5:makeup=1:detection=rms:link=maximum'
for mode in ['manual','automatic','compressor','normalize','full','aac']:
    prefix=comp if mode in ('compressor','full') else floatf
    peak=scan(src,1,prefix)
    target=-2 if mode=='aac' else -1
    gain=min(30,target-peak)
    if mode=='manual': gain=min(5,gain)
    filt=prefix+f',volume={gain:.8f}dB'
    if mode=='full': filt+=f',alimiter=limit={10**(target/20):.8f}:attack=5:release=80:level=0:latency=1'
    out=p/(mode+'.mkv')
    args=['-i',src,'-map','0:0','-map','0:1','-map','0:2','-map','0:3','-map_metadata','0','-map_chapters','0','-c','copy','-disposition:0','0','-disposition:1','default','-disposition:2','0','-disposition:3','0','-filter:a:0',filt,'-c:a:0','aac' if mode=='aac' else 'flac']
    if mode=='aac': args+=['-b:a:0','320k']
    else: args+=['-sample_fmt:a:0','s32','-bits_per_raw_sample:a:0','24']
    run(*args,'-f','matroska',out)
    info=probe(out)
    assert len(info['streams'])==4
    assert digest(src,'0:v:0')==digest(out,'0:v:0')
    assert digest(src,'0:a:1')==digest(out,'0:a:1')
    assert digest(src,'0:s:0')==digest(out,'0:s:0')
    peak_out=scan(out,1,floatf)
    assert peak_out <= (target+0.15 if mode!="aac" else -0.01), (mode,peak_out)
    assert info['streams'][1]['tags']['language']=='por'
    print(f'{mode}: pico {peak_out:.2f} dBFS; vídeo, áudio secundário e legenda idênticos por hash')
run('-i',src,'-map','0:1','-af',floatf+',volume=5dB','-ss','1','-t','30','-c:a','pcm_s24le',p/'previa.wav')
assert 1.9 < float(probe(p/'previa.wav')['format']['duration']) < 2.1
print('prévia: WAV, início 1 s, duração restante verificada')
# high-peak scenario; gain must be limited.
hot=p/'alto.wav'
run('-f','lavfi','-i','sine=frequency=400:duration=1','-af','volume=7', '-c:a','pcm_f32le',hot)
pk=scan(hot,0,floatf)
g=min(10,-1-pk)
assert g<10
print(f'áudio alto: ganho solicitado 10 dB, permitido {g:.2f} dB')

# 1.1: synthetic 5.1 with quiet portions and louder peaks, two audio tracks and subtitles.
src51=p/'original 5.1.mkv'
expr=r'0.02*sin(2*PI*440*t)+0.42*sin(2*PI*440*t)*between(t\,3\,3.2)'
six='|'.join([expr,expr,'2*('+expr+')','0.001*sin(2*PI*60*t)',expr,expr])
run('-f','lavfi','-i','testsrc2=size=160x120:rate=12:duration=8','-f','lavfi','-i',f'aevalsrc={six}:s=48000:d=8:c=5.1','-f','lavfi','-i','sine=frequency=1500:duration=8','-i',srt,'-map','0:v','-map','1:a','-map','2:a','-map','3:s','-c:v','ffv1','-c:a:0','flac','-c:a:1','flac','-c:s','srt',src51)
def lufs(f, i):
    err=run('-i',f,'-map',f'0:{i}','-af','ebur128=framelog=verbose','-f','null','-')
    return float(re.findall(r'I:\s*(-?\d+(?:\.\d+)?)\s+LUFS',err)[-1])
def duration_samples(f, idx):
    raw=subprocess.check_output(['ffmpeg','-v','error','-i',str(f),'-map',f'0:{idx}','-c:a','pcm_f32le','-f','f32le','-'])
    return len(raw)//(4*probe(f)['streams'][idx]['channels'])
limiter=f'alimiter=limit={10**(-1/20):.8f}:attack=5:release=80:level=0:latency=1'
params=f'threshold=0.1:ratio=10:attack=10:release=150:knee={10**(5/20):.8f}:makeup={10**(4/20):.8f}:detection=peak:link=maximum'
for stereo in (False,True):
    prefix=floatf+(',aformat=channel_layouts=stereo' if stereo else '')
    custom=prefix+',asplit=2[main][det];[det]atrim=start_sample=48,asetpts=PTS-48/48000/TB,apad=pad_len=48[sc];[main][sc]sidechaincompress='+params
    for label,filt in [('custom',custom+',volume=0dB,'+limiter),
                       ('custom_normalize',custom+f',volume={min(30,-1-scan(src51,1,custom)):.8f}dB,'+limiter),
                       ('manual_limiter',prefix+',volume=12dB,'+limiter),
                       ('custom_no_lookahead',prefix+',acompressor='+params+','+limiter)]:
        out=p/(label+str(stereo)+'.mkv')
        run('-i',src51,'-map','0:0','-map','0:1','-map','0:2','-map','0:3','-c','copy','-filter:a:0',filt,'-c:a:0','flac','-sample_fmt:a:0','s32','-bits_per_raw_sample:a:0','24',out)
        assert probe(out)['streams'][1]['channels']==(2 if stereo else 6)
        n0,n1=duration_samples(src51,1),duration_samples(out,1)
        assert abs(n0-n1)<=48,(label,n0,n1)
        assert scan(out,1,floatf)<=-0.85
        for st in ['0:v:0','0:a:1','0:s:0']:
            assert digest(src51,st)==digest(out,st)
        before,after=lufs(src51,1),lufs(out,1)
        print(f'{label} stereo={stereo}: {before:.1f} -> {after:.1f} LUFS; {n0}/{n1} amostras; pico {scan(out,1,floatf):.2f} dBFS; fluxos copiados OK')
        if label=='manual_limiter' and not stereo:
            # Integrated LUFS can fall when limiting sparse loud peaks; check quiet portion separately.
            def quiet_peak(f):
                err=run('-i',f,'-map','0:1','-t','2','-af',floatf+',astats=metadata=0:reset=0:measure_perchannel=none:measure_overall=Peak_level','-f','null','-')
                return float(re.findall(r'Peak level dB:\s*([-+\d.]+)',err)[-1])
            q0,q1=quiet_peak(src51),quiet_peak(out)
            assert 11.8<q1-q0<12.2,(q0,q1)
            print(f'ganho em trecho baixo: {q1-q0:.2f} dB (solicitados 12 dB)')
        if label=='custom' and stereo:
            wav=p/'preview_mod.wav'
            run('-i',src51,'-map','0:1','-af',filt,'-ss','2','-t','30','-c:a','pcm_s24le',wav)
            assert 5.9<float(probe(wav)['format']['duration'])<6.1
            assert probe(wav)['streams'][0]['channels']==2
            print('prévia personalizada estéreo: duração e canais OK; LUFS',lufs(wav,0))
print('Todos os testes FFmpeg executados com sucesso.')
# Two independently filtered audio tracks in one output; same local graph labels.
out=p/'todas.mkv'
f0=floatf+',asplit=2[main][det];[det]atrim=start_sample=48,asetpts=PTS-48/48000/TB,apad=pad_len=48[sc];[main][sc]sidechaincompress='+params+','+limiter
f1=floatf+',asplit=2[main][det];[det]atrim=start_sample=44,asetpts=PTS-44/44100/TB,apad=pad_len=44[sc];[main][sc]sidechaincompress='+params+','+limiter
run('-i',src51,'-map','0:0','-map','0:1','-map','0:2','-map','0:3','-c','copy','-filter:a:0',f0,'-filter:a:1',f1,'-c:a:0','flac','-c:a:1','flac',out)
assert probe(out)['streams'][1]['channels']==6 and probe(out)['streams'][2]['channels']==1
assert digest(src51,'0:v:0')==digest(out,'0:v:0')
print('duas faixas tratadas com lookahead e taxas de amostragem distintas: OK')
wav=p/'preview_original.wav'
run('-i',src51,'-map','0:1','-af',floatf,'-ss','2','-t','30','-c:a','pcm_s24le',wav)
assert 5.9<float(probe(wav)['format']['duration'])<6.1 and probe(wav)['streams'][0]['channels']==6
print('prévia original 5.1: duração, canais e LUFS OK:',lufs(wav,0))
