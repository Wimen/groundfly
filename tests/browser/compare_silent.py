"""Bounded, aggregate-only comparison. No microphone, screen, page requests or desktop access."""
from pathlib import Path
import json, os, re, subprocess as sp, sys
from webrtc import HOST

def compare():
    key=os.environ.pop("DASHSCOPE_API_KEY","")
    base=os.environ.pop("DASHSCOPE_BASE_URL","").strip()
    if re.fullmatch("llm-[a-z0-9-]{1,59}",base):
        base+=".cn-beijing.maas.aliyuncs.com"
    if not base.startswith("https://"):
        base="https://"+base
    if not key or not HOST.fullmatch(base): raise SystemExit("Missing live configuration")
    for arm in ("late","pixels","ax","speech","ax","late","speech","pixels"):
        try:
            r=sp.run([sys.executable,"-B",str(Path(__file__).with_name("webrtc.py")),"--qwen-continuation","--probe",arm],
                     capture_output=True,text=True,timeout=40,env=dict(os.environ,DASHSCOPE_BASE_URL=base,DASHSCOPE_API_KEY=key))
            result=json.loads(r.stdout)
            assert result.get("peer")=="qwen" and result.get("arm")==arm
        except Exception:
            raise SystemExit("No aggregate probe result")
        print(json.dumps(result,separators=(',',':')),flush=True)
        # A correctly detected stale target is useful evidence. All service
        # errors, unexpected exchanges, quota or billing problems stop the job.
        if result.get("error") not in (None,"stale_code","wrong_fresh_code","unexpected_format"):
            raise SystemExit("Stop on provider or protocol failure")
        if not result.get("closed") or not result.get("causalOrder") or not result.get("receipt"):
            raise SystemExit("Missing causality or cleanup")
        if not result.get("pass") and result.get('error') is None:
            raise SystemExit("Invalid comparison")
if __name__=="__main__":
    compare()
