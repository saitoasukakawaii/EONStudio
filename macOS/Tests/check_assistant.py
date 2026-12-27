"""Exercise all five desktop provider routes offline, using fake CLI endpoints."""
import json,subprocess,sys,tempfile,os
from pathlib import Path

runtime,host,output=[Path(x).resolve() for x in sys.argv[1:4]]
output.mkdir(parents=True,exist_ok=True)
def call(action="assistant",refuse=False,**kwargs):
    obj={"root":str(output),"action":action,**kwargs}
    p=subprocess.run([host,runtime/"Cardio.dll"],input=json.dumps(obj)+"\n",capture_output=True,text=True,timeout=90)
    assert "private-marker" not in p.stdout+p.stderr
    r=json.loads(p.stdout.splitlines()[-1])
    if refuse:
        assert p.returncode and r.get("failure"),str(r)[:90]
        return r["failure"]
    assert p.returncode==0 and "result" in r,str(r)[:90]
    return r["result"]

def cli(name,source):
    path=output/name
    path.write_text("#!/usr/bin/env python3\nimport json,sys,os\n"+source)
    path.chmod(0o700)
    return str(path)

catalog=call("catalog")["providers"]
assert {c["id"] for c in catalog}=={"Codex","OpenAI","GeminiCli","DeepSeek","Gemini"}
for provider in ["OpenAI","DeepSeek","Gemini"]:
    reject=call(provider=provider,operation="ask",question="fixture",model="dummy",key="",refuse=True)
    assert "Key" in reject
    assert "Key" in call(provider=provider,operation="models",key="",refuse=True)
gemini=cli("gemini-api",r'''
assert os.environ["GEMINI_API_KEY"]=="private-marker"
assert all("private-marker" not in arg for arg in sys.argv)
assert "--no-keyring" in sys.argv and "--no-interactive" in sys.argv
if sys.argv[1]=="models":
    print(json.dumps({"models":[{"name":"models/dummy"}]}))
else:
    data=json.load(sys.stdin)
    assert data["model"]=="dummy" and "fixture" in data["input"] and not data["store"]
    print(json.dumps({"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":"local-only"}]}]}))
''')
g=dict(executable=gemini,provider="GeminiCli",key="private-marker")
assert call(**g,operation="models")["models"]==["dummy"]
assert call(**g,operation="ask",model="dummy",question="fixture")["answer"]=="local-only"
codex=cli("codex",r'''
assert sys.argv[1:4]==["app-server","--listen","stdio://"]
assert "features.shell_tool=false" in sys.argv
assert os.path.basename(os.getcwd())=="empty"
def emit(**data):print(json.dumps(data),flush=True)
while True:
    request=json.loads(input())
    title=request["method"]
    if title=="initialized":continue
    params=request.get("params") or {}
    name=request["id"]
    if title in ("initialize","account/logout"):result={}
    elif title=="account/read":result={"account":{"type":"chatgpt","email":"offline-fixture","planType":"test"}}
    elif title=="model/list":result={"data":[{"model":"dummy","supportedReasoningEfforts":[{"reasoningEffort":"high"}]}]}
    elif title=="thread/start":
        assert params["approvalPolicy"]=="never" and params["sandbox"]=="read-only" and params["ephemeral"]
        result={"approvalPolicy":"never","modelProvider":"openai","sandbox":{"type":"readOnly","networkAccess":False},"thread":{"id":"test"}}
    elif title=="turn/start":
        assert "fixture" in params["input"][0]["text"]
        result={"turn":{"id":"t"}}
        text='local reply\nEON_EDIT {"parameter":"Ep","before":0.07,"after":0.08}'
        emit(method="item/completed",params={"threadId":"test","turnId":"t","item":{"type":"agentMessage","text":text}})
        emit(method="turn/completed",params={"threadId":"test","turn":{"id":"t","status":"completed"}})
    else:raise ValueError("unknown operation")
    emit(id=name,result=result)
''')
c=dict(executable=codex,provider="Codex")
assert "offline-fixture" in call(**c,operation="status")["status"]
assert call(**c,operation="models")["efforts"]["dummy"]==["high"]
conversation=[dict(question="Q",answer="A") for _ in range(7)]
prompt=dict(**c,operation="ask",model="dummy",question="fixture",history=conversation)
assert not call(**prompt).get("proposal")
r=call(**prompt,execute=True)
assert r["proposal"]["after"]==.08 and r["retained"]==4
context=call("assistantContext",example="default",id="LV")
assert context["editable"] and "Ep" in context["text"]
state=call("assistantApply",id="LV",answer=r["answer"],example="default")["state"]
assert next(n for n in state["canvas"]["nodes"] if n["id"]=="LV")["params"]["Ep"]==.08
call("assistantApply",id="LV",answer=r["answer"],state=state,refuse=True)
call("assistantApply",id="LV",answer=r["answer"].replace("0.08","-1"),example="default",refuse=True)
call("assistantApply",id="LV",answer=r["answer"]+" suffix",example="default",refuse=True)
print("PASS offline Codex + Gemini CLI, 3 API credential guards, bounded history, plan and explicit validated edit")
