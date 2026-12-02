#!/usr/bin/python3 -I
"""Prepare and verify narrowly scoped LIVE Dulche recovery qualification fixtures.

The dependency failure and worker termination are intentional fault injection.
This is a real-process/recovery smoke test, not complex development qualification.
No recipe is registered and no service is restarted by preparation.
"""
from __future__ import annotations
import argparse
import hashlib
import fcntl
import http.client
import json
import math
import os
from pathlib import Path
import re
import resource
import signal
import socket
import stat
import sys
import time
import uuid

SCHEMA = "dulche-live-harness-qualification-v1"
CASES = ("tool-failure", "worker-termination", "checkpoint-restart")


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read(path, maximum=4*1024*1024):
    path = Path(path)
    require(path.is_absolute() and ".." not in path.parts, "Absolute owner path required")
    parent = os.open("/", os.O_PATH | os.O_DIRECTORY | os.O_CLOEXEC)
    try:
        for part in path.parts[1:-1]:
            child = os.open(part, os.O_PATH | os.O_DIRECTORY | os.O_NOFOLLOW | os.O_CLOEXEC, dir_fd=parent)
            os.close(parent)
            parent = child
        fd = os.open(path.name, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK | os.O_CLOEXEC, dir_fd=parent)
    finally:
        os.close(parent)
    with os.fdopen(fd, "rb") as f:
        a = os.fstat(f.fileno())
        require(stat.S_ISREG(a.st_mode) and a.st_uid == os.getuid() and a.st_size <= maximum, "Invalid private fixture file")
        data = f.read(maximum+1)
        b = os.fstat(f.fileno())
    require(len(data) <= maximum and all(getattr(a,k)==getattr(b,k) for k in
            ("st_dev","st_ino","st_size","st_mtime_ns","st_ctime_ns")), "Fixture changed during read")
    return data


def write_new(path, value, mode=0o400):
    raw = value if isinstance(value, bytes) else (json.dumps(value, sort_keys=True, indent=2)+"\n").encode()
    fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY | os.O_NOFOLLOW, mode)
    with os.fdopen(fd,"wb") as f:
        f.write(raw); f.flush(); os.fsync(f.fileno())
    return {"path":str(path),"sha256":hashlib.sha256(raw).hexdigest()}


def pinned(reference):
    raw=read(reference["path"])
    require(hashlib.sha256(raw).hexdigest()==reference["sha256"], "Fixture input changed")
    return raw


def identity(pid):
    raw=Path("/proc")/str(pid)/"stat"
    fields=raw.read_text().rsplit(")",1)[1].split()
    return {"pid":pid,"starttime_ticks":int(fields[19]),"pgid":int(fields[2])}


def prepare(output, model):
    output=Path(output)
    require(output.is_absolute() and output.parent.resolve()==output.parent and not output.exists()
            and not output.is_symlink(), "Use a fresh canonical qualification directory")
    require(output.parent.stat().st_uid==os.getuid(), "Qualification parent must belong to this user")
    require(isinstance(model,str) and 1<=len(model)<=200, "Select an actual local model identifier")
    os.umask(0o077)
    output.mkdir(mode=0o700)
    nonce=uuid.uuid4().hex
    worker=write_new(output/"worker",Path(__file__).read_bytes(),0o500)
    recipes={}
    requests={}
    for case in CASES:
        folder=output/case
        folder.mkdir(mode=0o700)
        operations=("wait","recover") if case=="worker-termination" else ("fail","recover")
        names=[]
        for operation in operations:
            name="qualification-"+nonce+"-"+case+"-"+operation
            names.append(name)
            recipes[name]={"argv":[worker["path"],"worker","--root",str(output),"--nonce",nonce,
                                  "--case",case,"--operation",operation],
                           "cwd":str(folder),"input_pins":[worker],"timeout_s":60,"retry_safe":True}
        token="CHECKPOINT_"+case.upper().replace("-","_")
        steps=[{"type":"generate","payload":{"model":model,"messages":[{"role":"user",
                "content":"Reply with exactly "+token+" and no additional text."}],"temperature":0,
                "max_tokens":32,"stream":False,"chat_template_kwargs":{"enable_thinking":False}}},
               {"type":"recipe","name":names[0]}]
        if len(names)>1:
            steps[1]["alternatives"]=[{"name":names[1]}]
        requests[case]={"model":model,"objective":"Live recovery qualification "+case+" "+nonce,
                        "recovery":{"resume_on_restart":True,"max_retries":3,"backoff_seconds":30.0 if case=="checkpoint-restart" else 0.25},"steps":steps}
    manifest={"schema":SCHEMA,"nonce":nonce,"root":str(output),"worker":worker,"recipes":recipes,
              "requests":requests,"scope":"Intentional fault injection with real local inference and OS child processes; no GPU/training or complex-development qualification"}
    return write_new(output/"manifest.json",manifest)


def load_manifest(path, checksum):
    value=json.loads(pinned({"path":path,"sha256":checksum}))
    require(value.get("schema")==SCHEMA and re.fullmatch(r"[0-9a-f]{32}",value.get("nonce","")),
            "Invalid live qualification manifest")
    root=Path(value["root"])
    require(root.resolve()==root and root.stat().st_uid==os.getuid() and not root.stat().st_mode&0o077,
            "Private canonical qualification root required")
    pinned(value["worker"])
    return value


def worker(root, nonce, case, operation):
    root=Path(root)
    require(root.resolve()==root and root.stat().st_uid==os.getuid() and not root.stat().st_mode&0o077,
            "Private canonical fixture root required")
    require(re.fullmatch(r"[0-9a-f]{32}",nonce) and case in CASES, "Invalid fixture identity")
    manifest=json.loads(read(root/"manifest.json"))
    require(manifest["schema"]==SCHEMA and manifest["nonce"]==nonce and manifest["root"]==str(root),
            "Worker belongs to another qualification")
    allowed={"tool-failure":("fail","recover"),"worker-termination":("wait","recover"),"checkpoint-restart":("fail","recover")}
    require(operation in allowed[case],"Unsupported case operation")
    folder=root/case
    require(folder.is_dir() and not folder.is_symlink() and folder.stat().st_uid==os.getuid(), "Invalid case directory")
    resource.setrlimit(resource.RLIMIT_CPU,(3,3))
    resource.setrlimit(resource.RLIMIT_AS,(128*1024*1024,128*1024*1024))
    resource.setrlimit(resource.RLIMIT_FSIZE,(65536,65536))
    binding={"schema":SCHEMA,"nonce":nonce,"case":case,"operation":operation,**identity(os.getpid())}
    write_new(folder/(operation+"-dispatch.json"),binding)
    if operation=="fail" and case in ("tool-failure","checkpoint-restart"):
        # Deliberately missing isolated dependency; the approved alternative is meaningful.
        __import__("nine_to_one_intentionally_missing_qualification_dependency_"+nonce)
        raise RuntimeError("Expected missing dependency unexpectedly exists")
    if operation=="wait" and case=="worker-termination":
        write_new(folder/"worker.json",binding)
        time.sleep(45)
        raise RuntimeError("Expected exact worker termination was not injected")
    if operation=="recover" and case in CASES:
        prior="wait" if case=="worker-termination" else "fail"
        original=json.loads(read(folder/(prior+"-dispatch.json")))
        require(original["nonce"]==nonce and original["case"]==case, "Missing prior failed worker")
        try: current=identity(original["pid"])
        except FileNotFoundError: current=None
        require(current is None or current["starttime_ticks"]!=original["starttime_ticks"],
                "Original fixture process still exists; recovery cannot claim settlement")
    else:
        raise ValueError("Unsupported fixture operation")
    receipt={**binding,"completed":True,"scope":"Live process fixture only"}
    write_new(folder/"receipt.json",receipt)
    print(json.dumps(receipt,sort_keys=True))
    return 0


class Local(http.client.HTTPConnection):
    def __init__(self,path):
        super().__init__("localhost",timeout=10);self.path=path
    def connect(self):
        self.sock=socket.socket(socket.AF_UNIX,socket.SOCK_STREAM);self.sock.settimeout(self.timeout);self.sock.connect(self.path)


def get(socket_path,path):
    c=Local(socket_path)
    try:
        c.request("GET",path);r=c.getresponse();raw=r.read(4*1024*1024+1)
        require(r.status==200 and len(raw)<=4*1024*1024,"Actual service observation failed")
        return json.loads(raw)
    finally:c.close()


def observed(manifest,case,run,socket_path):
    require(case in CASES and re.fullmatch(r"[0-9a-f]{32}",run), "Exact case/run identity required")
    status=get(socket_path,"/v1/agents/"+run)
    expected=manifest["requests"][case]
    request=status.get("request",{})
    require(status.get("id")==run and request.get("model")==expected["model"] and
            request.get("objective")==expected["objective"] and
            len(request.get("steps",[]))==len(expected["steps"]), "Run does not belong to this fixture")
    require(set(request)<=set(expected)|{"kind","not_before"} and request.get("kind")=="agent" and
            request.get("recovery")==expected["recovery"],"Admitted recovery policy or request fields differ")
    for actual,wanted in zip(request["steps"],expected["steps"]):
        wanted=json.loads(json.dumps(wanted))
        if wanted["type"]=="generate":
            if "adapter_binding_id" in actual.get("payload",{}):
                wanted["payload"]["adapter_binding_id"]=""
        else:
            wanted["recipe_hash"]=hashlib.sha256(json.dumps(manifest["recipes"][wanted["name"]],sort_keys=True).encode()).hexdigest()
            for other in wanted.get("alternatives",[]):
                other["recipe_hash"]=hashlib.sha256(json.dumps(manifest["recipes"][other["name"]],sort_keys=True).encode()).hexdigest()
        require(actual==wanted,"Exact admitted generation, alternative or recipe identity differs")
    due=request.get("not_before",0)
    require(type(due) in (int,float) and math.isfinite(due) and
            due==0,"Queued timing differs from qualification")
    return status


def terminate(manifest,case,run,socket_path):
    require(case=="worker-termination","Only the dedicated waiting fixture may be terminated")
    status=observed(manifest,case,run,socket_path)
    require(status["state"]=="running" and status["step"]==1 and status.get("reason")=="recipe dispatched",
            "Dedicated fixture is not the currently dispatched action")
    folder=Path(manifest["root"])/case
    prior=json.loads(read(folder/"worker.json"))
    require(prior.get("nonce")==manifest["nonce"] and prior.get("case")==case and prior.get("operation")=="wait",
            "Dedicated worker marker differs")
    pid=prior["pid"]
    require(type(pid) is int and pid>1 and prior["pgid"]==pid,"Unexpected worker process group")
    fd=os.pidfd_open(pid)
    try:
        actual=identity(pid)
        require(all(actual[k]==prior[k] for k in actual),"Dedicated process was replaced")
        require(Path("/proc",str(pid)).stat().st_uid==os.getuid(),"Unexpected worker owner")
        argv=(Path("/proc")/str(pid)/"cmdline").read_bytes().split(b"\0")
        expected=manifest["recipes"][manifest["requests"][case]["steps"][1]["name"]]["argv"][1:]
        actual_argv=[part for part in argv if part]
        require(actual_argv[-len(expected):]==[os.fsencode(value) for value in expected],
                "Dedicated process command differs from the reviewed fixture")
        require((Path("/proc")/str(pid)/"exe").resolve()==Path("/usr/bin/python3").resolve(),
                "Dedicated process interpreter changed")
        require((Path("/proc")/str(pid)/"cwd").resolve()==folder,"Dedicated process directory differs")
        prefix=actual_argv[:-len(expected)]
        require(len(prefix)==3 and prefix[0]==b"/usr/bin/python3" and prefix[1]==b"-I" and
                re.fullmatch(rb"/proc/self/fd/[0-9]+",prefix[2]),"Dedicated worker is not the sealed interpreter invocation")
        script_fd=int(prefix[2].rsplit(b"/",1)[1])
        sealed=os.open(Path("/proc")/str(pid)/"fd"/str(script_fd),os.O_RDONLY|os.O_CLOEXEC)
        try:
            info=os.fstat(sealed)
            require(stat.S_ISREG(info.st_mode) and info.st_size<=4*1024*1024,"Unexpected sealed source")
            raw=os.read(sealed,4*1024*1024+1)
            required=fcntl.F_SEAL_WRITE|fcntl.F_SEAL_GROW|fcntl.F_SEAL_SHRINK|fcntl.F_SEAL_SEAL
            require(hashlib.sha256(raw).hexdigest()==manifest["worker"]["sha256"] and
                    fcntl.fcntl(sealed,fcntl.F_GET_SEALS)&required==required,"Dedicated executable bytes or seals differ")
        finally:os.close(sealed)
        events=get(socket_path,"/v1/agents/"+run+"/events?after=0")["items"]
        dispatches=[e for e in events if e["kind"]=="dispatch"]
        require(len(dispatches)==1,"Dedicated run does not have one initial dispatch")
        dispatch=dispatches[0]["data"]
        recipe=manifest["recipes"][manifest["requests"][case]["steps"][1]["name"]]
        require(dispatch.get("recipe")==manifest["requests"][case]["steps"][1]["name"] and
                dispatch.get("hash")==hashlib.sha256(json.dumps(recipe,sort_keys=True).encode()).hexdigest() and
                dispatch.get("execution")=="sealed-memfd-script-v1" and
                dispatch.get("executable_sha256")==manifest["worker"]["sha256"],"Dedicated dispatch identity differs")
        log=Path(dispatch["log"])
        require(log.is_absolute() and not log.is_symlink() and log.stat().st_uid==os.getuid(),"Unexpected dispatch log")
        expected_log=log.stat()
        require(stat.S_ISREG(expected_log.st_mode),"Dispatch log is not a regular file")
        for number in (1,2):
            actual_log=(Path("/proc")/str(pid)/"fd"/str(number)).stat()
            require((actual_log.st_dev,actual_log.st_ino)==(expected_log.st_dev,expected_log.st_ino),
                    "Dedicated process belongs to another run's dispatch log")
        require(identity(pid)==actual,"Dedicated process changed before pidfd signal")
        signal.pidfd_send_signal(fd,signal.SIGTERM)
    finally:os.close(fd)
    return write_new(folder/"termination.json",{"schema":SCHEMA,"run":run,"worker":prior,
                                               "signal":"SIGTERM","mechanism":"pidfd","at":time.time()})


def verify(manifest,case,run,socket_path):
    status=observed(manifest,case,run,socket_path)
    require(status["state"]=="completed" and status["step"]==2 and len(status["completed_steps"])==2,
            "Real agent run is not completed")
    folder=Path(manifest["root"])/case
    receipt=json.loads(read(folder/"receipt.json"))
    operation="recover"
    dispatch_receipt=json.loads(read(folder/(operation+"-dispatch.json")))
    require(receipt.get("completed") is True and receipt.get("schema")==SCHEMA and
            receipt.get("nonce")==manifest["nonce"] and receipt.get("case")==case and
            receipt.get("operation")==operation and
            all(receipt.get(key)==dispatch_receipt.get(key) for key in ("pid","pgid","starttime_ticks")) and
            type(receipt.get("pid")) is int and receipt["pid"]>1 and receipt["pgid"]==receipt["pid"] and
            type(receipt.get("starttime_ticks")) is int and receipt["starttime_ticks"]>0,
            "Missing exact completed fixture receipt")
    try: current=identity(receipt["pid"])
    except FileNotFoundError: current=None
    require(current is None or current["starttime_ticks"]!=receipt["starttime_ticks"],
            "Completed fixture process has not settled")
    events=[];cursor=0
    for _ in range(8):
        rows=get(socket_path,"/v1/agents/"+run+"/events?after="+str(cursor))["items"]
        if not rows:break
        events.extend(rows);cursor=rows[-1]["seq"]
    else:raise ValueError("Qualification event bound exceeded")
    dispatch=[e["data"]["recipe"] for e in events if e["kind"]=="dispatch"]
    names=[step["name"] for step in manifest["requests"][case]["steps"] if step["type"]=="recipe"]
    names.append(manifest["requests"][case]["steps"][1]["alternatives"][0]["name"])
    retries=[e for e in events if e["kind"]=="retry_scheduled" and e["data"].get("strategy")==1]
    require(len(retries)==1,"No single actual alternate strategy recovery was recorded")
    if case=="checkpoint-restart":
        starts=[e["seq"] for e in events if e["kind"]=="generation_start"]
        dispatch_seq=[e["seq"] for e in events if e["kind"]=="dispatch"]
        require(len(starts)==1 and len(dispatch_seq)==2 and any(
                    e["kind"]=="restart_recovery" and e["data"].get("state")=="queued" and
                    e["data"].get("from_step")==1 and
                    starts[0]<dispatch_seq[0]<retries[0]["seq"]<e["seq"]<dispatch_seq[1] for e in events),
                "No actual completed-checkpoint restart recovery was recorded")
    require(dispatch==names,"Unexpected or repeated OS dispatch")
    for event in (e for e in events if e["kind"]=="dispatch"):
        recipe=manifest["recipes"][event["data"]["recipe"]]
        digest=hashlib.sha256(json.dumps(recipe,sort_keys=True).encode()).hexdigest()
        require(event["data"].get("hash")==digest and event["data"].get("execution")=="sealed-memfd-script-v1" and
                event["data"].get("executable_sha256")==manifest["worker"]["sha256"],
                "Actual dispatch does not bind the reviewed sealed recipe")
    final=status["completed_steps"][1]
    require(final.get("recipe")==names[-1] and final.get("exit_code")==0 and
            final.get("execution")=="sealed-memfd-script-v1" and
            final.get("executable_sha256")==manifest["worker"]["sha256"],"Successful recipe receipt differs")
    require(sum(e["kind"]=="generation_start" for e in events)==1,"The completed inference checkpoint was replayed")
    if case=="worker-termination":
        termination=json.loads(read(folder/"termination.json"))
        require(termination["run"]==run and termination["mechanism"]=="pidfd","Missing exact worker termination proof")
    checkpoint=status["completed_steps"][0]
    expected="CHECKPOINT_"+case.upper().replace("-","_")
    content=checkpoint["choices"][0]["message"]["content"]
    require(content.strip()==expected and checkpoint["choices"][0]["finish_reason"]=="stop",
            "Actual local inference did not produce the expected complete checkpoint")
    result={"schema":SCHEMA,"case":case,"run":run,"qualified":True,"scope":manifest["scope"],
            "actual_status":status,"events":events,"fixture_receipt":receipt,
            "registered_recipe_bytes_revalidated_by_scheduler":True,"gpu_qualified":False}
    return write_new(folder/"qualification.json",result)


def main():
    p=argparse.ArgumentParser(description=__doc__)
    sub=p.add_subparsers(dest="command",required=True)
    q=sub.add_parser("prepare");q.add_argument("--output",required=True);q.add_argument("--model",required=True)
    q=sub.add_parser("worker")
    for name in ("root","nonce","case","operation"):q.add_argument("--"+name,required=True)
    for name in ("verify","terminate"):
        q=sub.add_parser(name)
        for arg in ("manifest","sha256","case","run","socket"):q.add_argument("--"+arg,required=True)
    a=p.parse_args()
    if a.command=="worker":return worker(a.root,a.nonce,a.case,a.operation)
    if a.command=="prepare":result=prepare(a.output,a.model)
    else:
        manifest=load_manifest(a.manifest,a.sha256)
        result=(verify if a.command=="verify" else terminate)(manifest,a.case,a.run,a.socket)
    print(json.dumps(result,sort_keys=True));return 0


if __name__=="__main__":
    raise SystemExit(main())
