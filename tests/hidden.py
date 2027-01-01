# hidden.py <лог> <exe> [арг...] — запуск на отдельном невидимом рабочем столе, когда нет матча и выбора чемпионов
import ctypes as C, ctypes.wintypes as W, sys, subprocess, re, time, os, msvcrt, json
def phase():
    o=subprocess.run(['powershell','-NoProfile','-Command',"(Get-CimInstance Win32_Process -Filter \"Name='LeagueClientUx.exe'\"|select -First 1).CommandLine; if(Get-Process 'League of Legends' -EA SilentlyContinue){'GAME'}"],capture_output=True,text=True,errors='replace').stdout
    if re.search(r'^GAME',o,re.M): return 'InProgress'
    p=re.search(r'--app-port=(\d+)',o); t=re.search(r'--remoting-auth-token=([\w-]+)',o)
    if not p: return 'None'
    return subprocess.run(['curl','-sk','-m','5','-u','riot:'+t[1],f'https://127.0.0.1:{p[1]}/lol-gameflow/v1/gameflow-phase'],capture_output=True,text=True).stdout.strip('"\n ') or '?'
BUSY={'Matchmaking','ReadyCheck','ChampSelect','GameStart','InProgress','Reconnect','WaitingForStats','?'}
def run(log,args,cwd=None,timeout=600,env=None):
    while (p:=phase()) in BUSY: print('жду, фаза',p,flush=True); time.sleep(60)
    k=C.WinDLL('kernel32',use_last_error=True); u=C.WinDLL('user32',use_last_error=True)
    u.CreateDesktopW.restype=W.HANDLE; u.CreateDesktopW.argtypes=[W.LPCWSTR,C.c_void_p,C.c_void_p,W.DWORD,W.DWORD,C.c_void_p]
    name=f'cp-tests-{os.getpid()}'; d=u.CreateDesktopW(name,None,None,0,0x10000000,None)
    assert d,C.get_last_error()
    class SI(C.Structure): _fields_=[('cb',W.DWORD),('r',W.LPWSTR),('desk',W.LPWSTR),('title',W.LPWSTR)]+[(x,W.DWORD) for x in ('x','y','xs','ys','xc','yc','fill','flags')]+[('show',W.WORD),('r2',W.WORD),('lp',C.c_void_p),('i',W.HANDLE),('o',W.HANDLE),('e',W.HANDLE)]
    class PI(C.Structure): _fields_=[('p',W.HANDLE),('t',W.HANDLE),('pid',W.DWORD),('tid',W.DWORD)]
    f=open(log,'wb'); h=msvcrt.get_osfhandle(f.fileno()); os.set_handle_inheritable(h,True)
    si=SI(); si.cb=C.sizeof(SI); si.desk='WinSta0\\'+name; si.flags=0x100; si.o=si.e=h; pi=PI()
    if env: os.environ.update(env)
    ok=k.CreateProcessW(None,C.create_unicode_buffer(subprocess.list2cmdline(args)),None,None,True,0x08000000,None,cwd,C.byref(si),C.byref(pi))
    assert ok,C.get_last_error()
    k.WaitForSingleObject.argtypes=[W.HANDLE,W.DWORD]
    r=k.WaitForSingleObject(pi.p,int(timeout*1000)); code=W.DWORD()
    if r: subprocess.run(['taskkill','/PID',str(pi.pid),'/T','/F'],capture_output=True); return 'timeout'
    k.GetExitCodeProcess.argtypes=[W.HANDLE,C.c_void_p]; k.GetExitCodeProcess(pi.p,C.byref(code)); f.close(); return code.value
if __name__=='__main__': print(phase() if len(sys.argv)<3 else run(sys.argv[1],sys.argv[2:]))
