#!/usr/bin/python3
"""Exclusive, guarded native Thunder guest executor. Stdout is binary protocol only."""
import fcntl
import hashlib
import json
import os
import pathlib
import shlex
import shutil
import signal
import subprocess
import sys
import time
import threading
import socket
import select
import secrets
import array

H = pathlib.Path.home()
D = H / '.local/state/9to1-independence/opencode-reconcile-20261130'
P = H / 'Documents/Codex/2026-11-27/operation-alora-round2-qwen45'
SSH = json.loads((P / 'trainer/v100/ssh-command.json').read_text())
GPU = 'GPU-b15521a1-14ac-96c1-7166-44abeb5db769'
GUEST = '/home/v100/volta-forever-test-20261128/thunder-native-executor-20261201'
UNIT = '9to1-thunder-native-expert-live'
stop = False

def request_stop(*_):
    global stop
    stop = True

def ssh(command, timeout=10):
    return subprocess.check_output([*SSH, command], stdin=subprocess.DEVNULL, text=True, timeout=timeout)

def guard():
    s = json.loads((H / 'strata-run/thermal_guard_status.json').read_text())
    v = s['devices']['v100']
    r = v['reading_full']
    ram = int(next(x.split()[1] for x in pathlib.Path('/proc/meminfo').read_text().splitlines() if x.startswith('MemAvailable:'))) // 1024
    if not (0 <= time.time() - s['ts'] < 6 and not s['halted'] and not v['stopped']
            and v['telemetry_ok'] and v['power_limit_verified'] and r['driver_ok']
            and r['temp'] < 68 and r['temp_mem'] < 67
            and abs(r['power_limit_active'] - 165) < .1
            and r['mem_total'] - r['mem_used'] >= 1024 * 2**20
            and ram >= 5120 and shutil.disk_usage(D).free >= 70 * 2**30):
        raise RuntimeError('native VM safety guard refused')
    return r

def gpu_idle():
    fields = ssh('nvidia-smi --query-gpu=uuid,memory.used,memory.free --format=csv,noheader,nounits').strip().split(',')
    return len(fields) == 3 and fields[0].strip() == GPU and int(fields[1]) < 128 and int(fields[2]) > 15000

def dulche_check():
    s = json.loads(subprocess.check_output(['curl','-fsS','--max-time','5','--unix-socket',
                str(pathlib.Path(os.environ.get('XDG_RUNTIME_DIR', f'/run/user/{os.getuid()}'))/'9to1-dulche/api.sock'),
                'http://localhost/v1/status'], timeout=8))
    if s.get('stop_all'):
        raise RuntimeError('Dulche emergency stop active')
    for m in s.get('models', []):
        if 'v100' in m.get('physical_devices', []) and m.get('state') not in ('unloaded','suspended','failed','error'):
            raise RuntimeError('Dulche V100 owner already exists')

def main():
    budget = int(sys.argv[1])
    if not 4 * 2**20 <= budget <= 13 * 2**30:
        raise ValueError('invalid expert budget')
    signal.signal(signal.SIGTERM, request_stop)
    signal.signal(signal.SIGINT, request_stop)
    lock = pathlib.Path(os.environ.get('XDG_RUNTIME_DIR', f'/run/user/{os.getuid()}')) / 'dulche-v100-gguf.lock'
    fence = pathlib.Path(str(lock) + '.unverified.json')
    if os.path.lexists(fence):
        raise RuntimeError('unverified V100 ownership fence')
    fd = os.open(lock, os.O_CREAT | os.O_NOFOLLOW | os.O_CLOEXEC | os.O_RDWR, 0o600)
    proc = None
    claimed = False
    listener = None
    data_sock = None
    control = None
    try:
        fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
        guard()
        dulche_check()
        if not gpu_idle():
            raise RuntimeError('V100 not idle')
        pre = json.loads((D/'preflight.json').read_text())
        files = pre['files']
        model = hashlib.sha256(''.join(i['sha256'] for i in files if i['path'].endswith('.gguf')).encode()).hexdigest()
        adapter = next(i['sha256'] for i in files if i['path'].endswith('round2-alora.f32'))
        if not pre['passed'] or model != os.environ.get('THUNDER_VM_MODEL_DIGEST') or adapter != os.environ.get('THUNDER_VM_ADAPTER_DIGEST'):
            raise RuntimeError('model or adapter preflight mismatch')
        receipt = json.loads((D/'native-v100-candidate/qualification.json').read_text())
        if not receipt['qualified'] or ssh('sha256sum '+shlex.quote(GUEST)).split()[0] != receipt['binary_sha256']:
            raise RuntimeError('guest executable identity mismatch')
        cmd = ['systemd-run','--user','--unit='+UNIT,'--wait','--pipe','--collect',
               '-p','MemoryMax=768M','-p','MemorySwapMax=0','-p','TimeoutStopSec=5',
               'env','LD_LIBRARY_PATH=/home/v100/strata/lib','CUDA_VISIBLE_DEVICES='+GPU,GUEST,str(budget)]
        claimed = True
        if os.environ.get('THUNDER_VM_DIRECT') == '1':
            # The only listener is a short-lived private host-loopback port.
            # The guest learns a fresh one-time 256-bit nonce over pinned SSH.
            listener = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
            listener.bind(('127.0.0.1', 0))
            listener.listen(1)
            listener.settimeout(.5)
            port = listener.getsockname()[1]
            nonce = secrets.token_bytes(32)
            bootstrap = """import os,socket,sys
s=socket.create_connection(('10.0.2.2',int(sys.argv[1])),10)
s.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
s.sendall(bytes.fromhex(sys.argv[2]))
# The native executor uses blocking stdio, including while CUDA initialises.
s.setblocking(True)
os.dup2(s.fileno(),0)
os.dup2(s.fileno(),1)
s.close()
os.execv(sys.argv[3],sys.argv[3:])
"""
            # Keep the original guard/lease owner and systemd unit. Only the
            # inference payload bypasses SSH; no external TCP port is opened.
            cmd[-2:] = ['python3','-c',bootstrap,str(port),nonce.hex(),GUEST,str(budget)]
            proc = subprocess.Popen([*SSH, shlex.join(cmd)], stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=sys.stderr)
            deadline = time.monotonic()+15
            while time.monotonic()<deadline and proc.poll() is None and not stop:
                guard()
                try:
                    candidate, peer = listener.accept()
                except socket.timeout:
                    continue
                try:
                    candidate.settimeout(2)
                    received = bytearray()
                    while len(received)<32:
                        chunk = candidate.recv(32-len(received))
                        if not chunk: break
                        received.extend(chunk)
                    if peer[0]=='127.0.0.1' and secrets.compare_digest(received,nonce):
                        data_sock = candidate
                        break
                except OSError:
                    pass
                candidate.close()
            if data_sock is None:
                raise RuntimeError('private direct VM handshake failed')
            listener.close();listener=None
            data_sock.setsockopt(socket.IPPROTO_TCP,socket.TCP_NODELAY,1)
            data_sock.setblocking(False)
            control=socket.socket(fileno=os.dup(sys.stdin.fileno()))
            control.sendmsg([b'D'],[(socket.SOL_SOCKET,socket.SCM_RIGHTS,array.array('i',[data_sock.fileno()]))])
            print('THUNDER_VM_DIRECT_READY authenticated private virtio-net stream',file=sys.stderr,flush=True)
            last_status=time.monotonic()
            while proc.poll() is None and not stop:
                guard()
                if select.select([control],[],[],.5)[0]:
                    # Control channel carries no payload after handoff.
                    if not control.recv(1):break
                    raise RuntimeError('unexpected VM control data')
                if time.monotonic()-last_status>=5:
                    dulche_check()
                    last_status=time.monotonic()
            return proc.returncode if proc.returncode is not None else 0
        # Compatibility transport uses independent SSH stdin/stdout streams.
        proc = subprocess.Popen([*SSH, shlex.join(cmd)], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=sys.stderr, bufsize=0)
        relay_errors = []
        def relay(source, target, close_target=False):
            try:
                while True:
                    chunk = os.read(source.fileno(), 256 * 1024)
                    if not chunk:
                        break
                    view = memoryview(chunk)
                    while view:
                        n = os.write(target.fileno(), view)
                        if n <= 0:
                            raise RuntimeError('short relay write')
                        view = view[n:]
            except (OSError, ValueError, RuntimeError) as exc:
                relay_errors.append(str(exc))
            finally:
                if close_target:
                    target.close()
        up = threading.Thread(target=relay, args=(sys.stdin.buffer, proc.stdin, True), daemon=True)
        down = threading.Thread(target=relay, args=(proc.stdout, sys.stdout.buffer), daemon=True)
        up.start()
        down.start()
        last_status = time.monotonic()
        while proc.poll() is None and not stop:
            guard()
            if relay_errors:
                raise RuntimeError("VM relay failed: "+relay_errors[0])
            if time.monotonic() - last_status >= 5:
                dulche_check()
                last_status = time.monotonic()
            time.sleep(.5)
        down.join(timeout=2)
        return proc.returncode if proc.returncode is not None else 1
    finally:
        if listener is not None:listener.close()
        if data_sock is not None:
            try:data_sock.shutdown(socket.SHUT_RDWR)
            except OSError:pass
            data_sock.close()
        if control is not None:control.close()
        if claimed:
            try:
                # A collected transient unit may already be absent. The GPU
                # idle check below is the definitive release condition.
                try:
                    ssh('systemctl --user stop '+shlex.quote(UNIT)+'.service', timeout=8)
                except subprocess.CalledProcessError:
                    if not gpu_idle():
                        raise
                if proc and proc.poll() is None:
                    proc.terminate()
                    try:
                        proc.wait(timeout=3)
                    except subprocess.TimeoutExpired:
                        proc.kill()
                        proc.wait()
                deadline = time.monotonic()+8
                while not gpu_idle():
                    if time.monotonic() >= deadline:
                        raise RuntimeError('V100 cleanup not verified')
                    time.sleep(.5)
            except Exception as exc:
                fence.write_text(json.dumps({'reason':str(exc),'unit':UNIT,'at':time.time()}))
                print('V100 ownership fenced: '+str(exc), file=sys.stderr, flush=True)
        os.close(fd)

if __name__ == '__main__':
    try:
        sys.exit(main())
    except Exception as exc:
        print(str(exc), file=sys.stderr, flush=True)
        sys.exit(1)
