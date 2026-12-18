"""Real timestamp reconstruction. No change of speed or generated UI."""
import hashlib
import json
import pathlib
import shutil
import subprocess
import statistics
import wave
import imageio_ffmpeg

home = pathlib.Path('capture')
home.mkdir(exist_ok=True)
for f in (pathlib.Path('timing.json'), pathlib.Path('match-signal/events.jsonl')):
    if f.is_file():
        shutil.copy2(f, home / f.name)
timing = json.loads((home/'timing.json').read_text())
speech = timing['start']
assert 0 < speech < timing['end']
frames = sorted(pathlib.Path('frames').glob('[0-9]*.jpg'))
assert frames and int(frames[0].stem) <= speech
frames = [f for f in frames if int(f.stem) >= speech - 560]
ticks = [int(f.stem) for f in frames]
deltas = [b-a for a,b in zip(ticks,ticks[1:])]
assert 0 <= speech-ticks[0] < 600 and min(deltas)>0 and len(ticks)>10
end = min(timing['stop'], ticks[-1]+125)
assert end > ticks[-1] and ticks[-1] > timing['end']
offset=speech-ticks[0]
span=(end-ticks[0])/1000
audio=pathlib.Path('tests/Groundfly.Windows.Tests/request.wav')
with wave.open(str(audio)) as raw:
    assert raw.getframerate()==16000 and raw.getnchannels()==1 and raw.getsampwidth()==2
    length=raw.getnframes()/16
summary=dict(first_frame=ticks[0],last_frame=ticks[-1],speech_offset_ms=offset,frames=len(ticks),
    duration_s=span,median_gap_ms=statistics.median(deltas),max_gap_ms=max(deltas),
    input_sha256=hashlib.sha256(audio.read_bytes()).hexdigest(),pacing_error_ms=round(timing['end']-speech-length))
print('Reconstructed capture',summary,flush=True)
sequence=pathlib.Path('frames.ffconcat')
with sequence.open('w', encoding='ascii') as out:
    out.write('ffconcat version 1.0\n')
    for f,t,q in zip(frames,ticks,ticks[1:]+[end]):
        out.write(f"file '{f.as_posix()}'\noption framerate 1000\nduration {(q-t)/1000:.3f}\n")
    out.write(f"file '{frames[-1].as_posix()}'\noption framerate 1000\n")
ffmpeg=imageio_ffmpeg.get_ffmpeg_exe()
movie=home/'groundfly-windows-voice.mp4'
subprocess.run([ffmpeg,'-y','-v','error','-f','concat','-safe','0','-i',str(sequence),'-i',str(audio),
    '-filter_complex',f'[1:a]aresample=48000,adelay={offset}:all=1,apad[a]','-map','0:v:0','-map','[a]',
    '-vf','fps=24,format=yuv420p','-t',f'{span:.3f}','-c:v','libx264','-threads','3','-crf','14',
    '-preset','fast','-movflags','+faststart','-c:a','aac','-b:a','112k','-ar','48000','-ac','1',
    '-metadata','title=Groundfly | Edge | Real-time voice trial',str(movie)],check=True)
subprocess.run([ffmpeg,'-v','error','-xerror','-i',str(movie),'-f','null','-'],check=True)
summary['sha256']=hashlib.sha256(movie.read_bytes()).hexdigest()
(home/'media.json').write_text(json.dumps(summary,indent=2))
print('Decoded H.264 with request audio',summary['sha256'])
