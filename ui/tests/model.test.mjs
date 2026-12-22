import {test} from 'node:test'
import {appendReading,emptySeries,mergeReadings,connected} from '../src/telemetry.ts'
import assert from 'node:assert/strict'
import {chipStep,level,calendar,shift,elapsed,exact,processes,bindable,memPct,driverUtilization,pauseClock,pauseHint,resumeHint,pauseTitle,editableCommand,duration} from '../src/model.ts'
test('heatmap bin thresholds',()=>assert.deepEqual([0,1,3599,3600,14400,28800].map(level),[0,1,1,2,3,4]))
test('rolling 365 days, year boundary and Monday alignment',()=>{
  const c=calendar('2026-01-02',0)
  assert.equal(shift(c.first,364),c.last)
  assert.equal(new Date(c.days[0]).getUTCDay(),1)
  assert.equal(c.end,'2026-01-02')
})
test('leap day appears once, full year and 54-week layouts',()=>{
  const c=calendar('2026-12-15',2024)
  assert.equal(c.weeks,53)
  assert.equal(c.days.filter(d=>d==='2024-02-29').length,1)
  assert.equal(c.days.filter(d=>d>=c.first&&d<=c.last).length,366)
  assert.equal(calendar('2026-12-15',2012).weeks,54)
})
test('future days never included in selectable range',()=>assert.equal(calendar('2026-08-11',2026).end,'2026-08-11'))
test('long durations and zero time',()=>{
  assert.equal(exact(5721),'1 小时 35 分钟 21 秒')
  assert.equal(elapsed('2026-04-10T00:00:00Z','2026-04-11T03:01:02Z',0),'27:01:02')
  assert.equal(elapsed(null,null,0),'—')
})
test('reservation clock opens at the configured boundary and never renews after zero',()=>{
  const end=Date.parse('2026-12-22T08:00:00Z')
  const job={pauseUntil:new Date(end).toISOString(),pauseMinutes:20,renewWindowMinutes:5}
  assert.equal(pauseClock(job,end-300001).ready,false)
  assert.deepEqual(pauseClock(job,end-300000),{seconds:300,clock:'05:00',ready:true,tone:'renewable'})
  assert.equal(pauseClock(job,end-1).clock,'00:01')
  assert.equal(pauseClock(job,end).ready,false)
  assert.equal(pauseClock(job,end+3000).clock,'00:00')
  assert.equal(pauseClock(job,end-86400000).clock,'24:00:00')
  assert.equal(duration(7200123),'02:00:00')
})
test('owner actions respect deferred starts, reserved slots and frozen commands',()=>{
  const task={status:'queued',mine:true,kind:'command',pauseMinutes:32,renewWindowMinutes:7}
  assert.match(pauseHint(task),/轮到你时才开始倒计时.*32 分钟.*7 分钟.*冻结/)
  assert.match(pauseHint({...task,status:'running'}),/停止本次执行及子进程.*重新执行/)
  for(const status of ['queued','held','paused']){
    assert.ok(editableCommand({...task,status}))
    assert.ok(!editableCommand({...task,status,mine:false}))
    assert.ok(!editableCommand({...task,status,kind:'manual'}))
  }
  assert.ok(!editableCommand({...task,status:'running'}))
  const late={...task,status:'paused',pauseCause:'timed_out',commandRunning:true}
  assert.ok(!editableCommand(late))
  assert.match(resumeHint(late),/0（无上限）.*原命令/)
  assert.match(pauseTitle(late),/仍在运行/)
  assert.match(pauseTitle({...late,pauseCause:'failed',commandRunning:false,exitCode:7}),/退出码 7/)
  assert.ok(!bindable({...task,kind:'manual',pauseOnTurn:true}))
  assert.ok(!bindable({...task,kind:'manual',status:'paused'}))
})
test('a claim candidate and alert for one process render once',()=>{
  const p={pid:5,instance:'x'}
  assert.equal(processes({gpu:{outside:[p]},candidates:[p,{pid:5,instance:'y'}]}).length,2)
})
test('manual binding requires own, unbound, live task',()=>{
  const t={mine:true,kind:'manual',status:'ready'}
  assert.ok(bindable(t))
  for(const change of [{mine:false},{kind:'command'},{pid:122},{status:'held'}])assert.ok(!bindable({...t,...change}))
})
test('missing memory is different from idle memory',()=>{
  assert.equal(memPct({usedMiB:-1,totalMiB:24564}),-1)
  assert.equal(memPct({usedMiB:0,totalMiB:24564}),0)
})
test('GPU face stays blue when cool and uses only available readings',()=>{
  for(const data of [[null,null],[-1,-1],[NaN,Infinity],[90,45],[42,null],[null,40]])assert.equal(chipStep(...data),0)
  assert.equal(chipStep(300,null),15)
  assert.equal(chipStep(null,70),15)
  assert.equal(chipStep(450,42),15)
})
test('GPU face warms monotonically, with red reserved for high temperature',()=>{
  assert.equal(chipStep(70,85),30)
  assert.equal(chipStep(800,150),30)
  assert.equal(chipStep(150,78),23)
  for(let i=1;i<=450;i++){
    assert.ok(chipStep(i,40)>=chipStep(i-1,40))
    assert.ok(chipStep(30,i)>=chipStep(30,i-1))
  }
  assert.equal(chipStep(151,36),chipStep(152,37))
})

const snap=(s=0)=>({uuid:'A',sampledAt:new Date(s*1000).toISOString(),utilization:34,utilizationSource:'nvidia',
  usedMiB:5,totalMiB:10,memoryBusyPercent:23,outside:[{pid:1}]})
const meter=(s,load=99)=>({type:'meter',uuid:'A',at:new Date(s*1000).toISOString(),load})
test('a snapshot updates VRAM without replacing a fresh one-second engine reading',()=>{
  let series=appendReading(emptySeries,snap())
  assert.equal(series.busy[0].value,23)
  assert.equal(series.windows[0].value,-1)
  series=appendReading(series,meter(1))
  series=appendReading(series,{...snap(2),utilizationSource:'windows',utilization:5,nvidiaUtilization:58,memoryBusyPercent:0,usedMiB:8})
  assert.deepEqual(series.windows.at(-1),{at:1000,value:99,live:true,seconds:1})
  assert.deepEqual(series.busy.at(-1),{at:2000,value:0})
  assert.equal(series.mem.at(-1).value,80)
  assert.equal(appendReading(series,meter(3,0)).windows.at(-1).value,0)
  assert.equal(appendReading(series,snap(4)).windows.at(-1).value,-1)
})
test('driver and engine load do not substitute for one another, including zero',()=>{
  const base={...snap(),utilizationSource:'windows',utilizationSeconds:3.1,utilization:0,nvidiaUtilization:null}
  const series=appendReading(emptySeries,base)
  assert.deepEqual(series.windows.at(-1),{at:0,value:0,live:false,seconds:3})
  assert.equal(driverUtilization(base),null)
  assert.equal(driverUtilization(snap()),34)
  assert.equal(driverUtilization({...snap(),nvidiaUtilization:0}),0)
  assert.equal(driverUtilization({...base,nvidiaUtilization:105}),null)
  assert.equal(driverUtilization({...base,nvidiaUtilization:-1}),null)
  assert.equal(driverUtilization(null),null)
  assert.equal(appendReading(series,{...snap(3),utilization:0}).windows.at(-1).value,-1)
  assert.equal(appendReading(series,{...snap(3),memoryBusyPercent:null}).busy.at(-1).value,-1)
})
test('each trend stores only its own samples and ignores out-of-order updates',()=>{
  let series=appendReading(emptySeries,snap())
  for(let i=1;i<=6;i++)series=appendReading(series,meter(i))
  assert.equal(series.busy.length,1)
  series=appendReading(series,snap(5))
  series=appendReading(series,{...snap(4),memoryBusyPercent:8})
  assert.deepEqual(series.busy.map(p=>p.at),[0,5000])
  assert.equal(series.windows.at(-1).at,6000)
  assert.equal(appendReading(series,meter(2)),series)
  series=appendReading(series,{...snap(5),memoryBusyPercent:54})
  assert.deepEqual(series.busy.map(p=>p.value),[23,54])
  series=appendReading(series,{...snap(6),uuid:'B'})
  assert.equal(series.windows.length,1)
  assert.equal(series.windows[0].value,-1)
  assert.equal(series.busy.length,1)
})
test('trend data stays bounded and never retains user processes',()=>{
  let series=appendReading(emptySeries,snap())
  for(let i=1;i<5000;i++){
    series=appendReading(series,meter(i))
    if(i%3===0)series=appendReading(series,snap(i))
  }
  assert.equal(series.windows.length,61)
  assert.equal(series.windows[0].at,4939000)
  assert.equal(series.busy.length,21)
  assert.equal(series.mem.length,21)
  assert.ok(!JSON.stringify(series).includes('pid'))
})
test('invalid or unrelated live samples do not rewrite the current GPU',()=>{
  const series=appendReading(emptySeries,snap())
  for(const packet of [{...meter(1),uuid:'B'},meter(1,101),meter(1,-1),meter(1,NaN),{...meter(1),at:'bad'}])assert.equal(appendReading(series,packet),series)
  assert.equal(appendReading(series,{...snap(),error:'lost'}),emptySeries)
  assert.equal(appendReading(series,null),emptySeries)
  assert.equal(appendReading(emptySeries,meter(2)),emptySeries)
})

const real=s=>({...snap(s),utilizationSource:'windows',utilization:31,utilizationSeconds:3})
const tray=s=>({uuid:'A',sampledAt:new Date(s*1000).toISOString(),gpuUtilization:40,utilizationSeconds:6,
  memoryPercent:54,memoryBusyPercent:6})
const continuous=points=>points.slice(1).every((p,i)=>connected(points[i],p))
test('tray replay preserves actual foreground and background cadences without fabricating seconds',()=>{
  let series=appendReading(emptySeries,real(0))
  series=appendReading(appendReading(series,meter(1)),meter(2))
  series=mergeReadings(series,real(18),[tray(9),tray(9),tray(15),{...tray(17),uuid:'B'}])
  series=appendReading(series,meter(19))
  assert.deepEqual(series.windows.map(p=>p.at/1000),[0,1,2,9,15,18,19])
  assert.deepEqual(series.mem.map(p=>p.at/1000),[0,9,15,18])
  assert.deepEqual(series.busy.map(p=>p.value),[23,6,6,23])
  for(const k of ['windows','mem','busy'])assert.ok(continuous(series[k]))
})
test('short and long restores retain the most recent minute and reset on GPU changes',()=>{
  const initial=appendReading(appendReading(emptySeries,real(0)),meter(1))
  const short=appendReading(mergeReadings(initial,real(6),[]),meter(7))
  assert.ok(continuous(short.windows) && continuous(short.mem))
  const long=mergeReadings(initial,real(90),Array.from({length:14},(_,i)=>tray(6+i*6)))
  assert.deepEqual(long.windows.map(p=>p.at/1000),[30,36,42,48,54,60,66,72,78,84,90])
  assert.ok(continuous(long.busy))
  const reset=mergeReadings(initial,{...real(10),uuid:'B'},[tray(6)])
  assert.equal(reset.uuid,'B')
  assert.equal(reset.windows.length,1)
})
test('real missing readings and missed tray intervals remain gaps',()=>{
  const initial=appendReading(emptySeries,real(0))
  const failed=mergeReadings(initial,real(14),[{...tray(6),gpuUtilization:null},tray(12)])
  assert.ok(!continuous(failed.windows) && continuous(failed.mem))
  assert.ok(!continuous(mergeReadings(initial,real(19),[tray(6),tray(18)]).windows))
  assert.ok(!continuous(appendReading(initial,real(7)).mem))
  assert.ok(!continuous([1,4].map(s=>({at:s*1000,value:42,live:true}))))
})
test('confirmed processes take precedence over monitoring and claim candidates by instance',()=>{
  const p={pid:20,instance:'first',averagePercent:46}
  const c={pid:21,instance:'second',candidateReason:'warming_up'}
  const s={gpu:{outside:[p]},monitorCandidates:[{...p,averagePercent:null},c],candidates:[c]}
  assert.deepEqual(processes(s),[p,c])
  assert.deepEqual(processes({...s,monitorCandidates:null,candidates:null}),[p])
})
