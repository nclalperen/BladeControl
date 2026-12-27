import os, subprocess, sys, time, re, glob
P='src/BladeControl.Runtime/BladeRuntime.cs'; F='src/BladeControl.Runtime/FanSpeedReader.cs'
src={p:open(p,encoding='utf-8-sig',newline='').read() for p in (P,F)}
crlf={p:'\r\n' in s for p,s in src.items()}
src={p:s.replace('\r\n','\n') for p,s in src.items()}
IS='''            if (!_fanSpeed.IsDue(_clock.MonotonicNow))
            {
                return;
            }

'''
TIME='''                   moreTries-- > 0 &&
                   nextCycle - _clock.MonotonicNow >=
                       FanSpeedReader.BetweenTries + FanSpeedReader.LongestExchange)
'''
FLAGW='while (!_serviceEndStopRequested &&\n                   !TryReadFanSpeed'
FLAGM='if (_serviceEndStopRequested ||\n            !_fanSpeed.IsDue(now) ||'
SWALLOW='''        catch (Exception)
        {
            // The loop sees a cancellation by itself.'''
GPS='''            state = _hardware.GetPerformanceState();
        }
        finally
        {
            _operationGate.Release();
        }

        _ = TryReadFanSpeed(nextCycle: null);
'''
M=[
('M00 unchanged',[]),
('M01 errors of the wait get out',[(P,SWALLOW,SWALLOW.replace('{\n','{\n            throw;\n',1))]),
('M02 no IsDue before the tries',[(P,IS,'')]),
('M03 no service-end check in the loop of tries',[(P,FLAGW,'while (!TryReadFanSpeed')]),
('M04 no service-end check under the gate',[(P,FLAGM,'if (!_fanSpeed.IsDue(now) ||')]),
('M05 M03 and M04 together',[(P,FLAGW,'while (!TryReadFanSpeed'),(P,FLAGM,'if (!_fanSpeed.IsDue(now) ||')]),
('M06 no time check before a wait',[(P,TIME,'                   moreTries-- > 0)\n')]),
('M07 time check before a wait only 60 ms',[(P,'FanSpeedReader.BetweenTries + FanSpeedReader.LongestExchange)','FanSpeedReader.LongestExchange)')]),
('M08 no time check under the gate',[(P,'SessionHoldsFans && start - now >= FanSpeedReader.LongestExchange','SessionHoldsFans')]),
('M09 the wait ignores the cancellation',[(P,'DelayAsync(FanSpeedReader.BetweenTries, cancellationToken)','DelayAsync(FanSpeedReader.BetweenTries, CancellationToken.None)')]),
('M10 three more tries',[(F,'MoreTries = 2','MoreTries = 3')]),
('M11 one more try',[(F,'MoreTries = 2','MoreTries = 1')]),
('M12 stands in line for 20 ms',[(P,'if (!_operationGate.Wait(0))','if (!_operationGate.Wait(20))')]),
('M13 old behaviour, one try',[(P,'''            if (!_operationGate.Wait(0))
            {
                return false;''','''            if (!_operationGate.Wait(0))
            {
                return true;''')]),
('M14 tries again also when a reading is not allowed',[(P,'''                if (!MayReadFanSpeed(nextCycle))
                {
                    return true;''','''                if (!MayReadFanSpeed(nextCycle))
                {
                    return false;''')]),
('M15 question for the mode: fans also after a failure',[(P,GPS,'''            state = _hardware.GetPerformanceState();
        }
        finally
        {
            _operationGate.Release();
            _ = TryReadFanSpeed(nextCycle: null);
        }

''')]),
('M16 no check of State Stopped outside the loop',[(P,': State == RuntimeState.Stopped && !HasALoop && !StopWouldHandOver();',': !HasALoop && !StopWouldHandOver();')]),
('M17 no check of HasALoop and handover outside the loop',[(P,': State == RuntimeState.Stopped && !HasALoop && !StopWouldHandOver();',': State == RuntimeState.Stopped;')]),
('M18 no check at all outside the loop',[(P,': State == RuntimeState.Stopped && !HasALoop && !StopWouldHandOver();',': true;')]),
('M19 no IsDue under the gate',[(P,FLAGM,'if (_serviceEndStopRequested ||')]),
('M20 no cancellation check before the first try',[(P,'if (goesOn && !cancellationToken.IsCancellationRequested)','if (goesOn)')]),
('M21 the reading leaves event lines',[(P,'                _lookInProgress = true;\n                _fanSpeed.Step','                _fanSpeed.Step')]),
('M22 no SessionHoldsFans in the loop',[(P,'SessionHoldsFans && start - now >=','start - now >=')]),
]
summary=[]
for name,edits in M:
    t=dict(src)
    for p,a,b in edits:
        assert t[p].count(a)==1,(name,p,t[p].count(a))
        t[p]=t[p].replace(a,b)
    if '--dry' in sys.argv: continue
    for p,s in t.items():
        open(p,'w',encoding='utf-8',newline='').write(s.replace('\n','\r\n') if crlf[p] else s)
    print('=====',name,flush=True)
    b=subprocess.run('dotnet build tests/BladeControl.Runtime.Tests -c Release --no-restore -v q -nologo',shell=True,capture_output=True,text=True,encoding='utf-8',errors='replace')
    if b.returncode:
        print(b.stdout[-3000:]); summary.append((name,'DID NOT BUILD')); continue
    try:
        r=subprocess.run('dotnet test tests/BladeControl.Runtime.Tests -c Release --no-build --filter "FullyQualifiedName~MeasuredFanSpeed|FullyQualifiedName~RegularLookTests|FullyQualifiedName~FanSpeed"',shell=True,capture_output=True,text=True,encoding='utf-8',errors='replace',timeout=420)
        out=r.stdout
        fails=re.findall(r'^\s+Failed (.+?) \[',out,re.M)
        tail=[l for l in out.splitlines() if 'Failed!' in l or 'Passed!' in l]
        res=('KILLED ' if r.returncode else 'SURVIVED ')+' '.join(tail)+' :: '+'; '.join(sorted(set(fails)))
    except subprocess.TimeoutExpired:
        res='KILLED by hang'
        subprocess.run('taskkill /F /IM testhost.exe',shell=True)
    print(res,flush=True); summary.append((name,res))
print('\n===== SUMMARY')
for n,r in summary: print(n,'=>',r)
