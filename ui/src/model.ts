export type MailSelection={ready:boolean;success:boolean;failure:boolean;timeout:boolean;cancelled:boolean}
export type MailView={
  enabled:boolean;bound:boolean;simulated:boolean;address?:string|null;sender?:string|null
  test?:string|null;challenge?:string|null;expires?:string|null;feedback?:string|null;demoCode?:string|null;warning?:string|null
}
export type Job = {
  personal?:boolean;personalPosition?:number|null
  pauseOnTurn:boolean; pauseUntil:string|null; pauseExpired:boolean; attempt:number
  pauseMinutes:number; renewWindowMinutes:number; extensionCount:number; previousRunMs:number; runSince:string|null
  commandRunning?:boolean; commandRevision?:number|null; pauseCause?:'failed'|'timed_out'|'interrupted'|null
  showTerminal?:boolean|null
  claimActivity?:{available:boolean; observedSeconds:number; cpuPercent:number|null; gpuPercent:number|null; ioKBps:number|null}|null
  notify?:MailSelection|null;readyDelivery?:string|null;finishDelivery?:string|null
  id:string; name:string; user:string; status:string; submittedAt:string; startedAt:string|null;
  endedAt:string|null; kind:'manual'|'command'; mine:boolean; pid:number|null; program:string|null;
  reason:string|null; exitCode:number|null; readyUntil:string|null; position:number|null; timeLimitMinutes:number|null
}
export type ProcessInfo = {
  processAveragePercent?:number|null
  gpuType?:'C'|'C+G'|'G'|null
  pid:number; program:string; user:string; sessionId:number; instance:string; attribution:string;
  averagePercent:number|null; observedSeconds:number; candidateReason?:'warming_up'|'below_threshold'|'no_counter'|null
}
export type Gpu = {
  uuid:string; name:string; sampledAt:string|null; error:string|null; utilization:number; temperature:number|null;
  pciBusId?:string|null; utilizationSource?:'windows'|'nvidia'|null; nvidiaUtilization?:number|null;
  utilizationSeconds?:number|null; averagePercent?:number|null;
  memoryBusyPercent?:number|null; smClockMHz?:number|null; memoryClockMHz?:number|null;
  powerLimitWatts?:number|null; performanceState?:string|null; powerLimited?:boolean|null; thermalLimited?:boolean|null;
  powerWatts:number|null; usedMiB:number; totalMiB:number; thresholdPercent:number; windowSeconds:number;
  outside:ProcessInfo[]; unmeasured:ProcessInfo[]; observing:number; counterWarning:string|null
}
export type TrendPoint = {
  uuid:string; sampledAt:string; gpuUtilization:number|null; utilizationSeconds:number|null;
  memoryPercent:number|null; memoryBusyPercent:number|null
}
export type Day = {date:string; activeSeconds:number; queueSeconds:number}
export type Report = {today:string; started:string; warning:string|null; days:Day[]}
export type ClientView={user:string;kind:string;version:string;session:number;pid:number;online:boolean;lastSeen:string}
export type ReleaseNote={version:string;date?:string|null;notes?:string|null;tip?:string|null}
export type NoticeMarkers={seen?:string|null;hidden?:string|null}
export type UpdateView={
  noticeId?:string|null;history?:ReleaseNote[]|null;waitingForIdle?:boolean
  service:string;desktop:string;client:string;managed:boolean;restart:boolean;phase:string
  target?:string;notes?:string;due?:string;message?:string;desktopOnly:boolean;clients?:ClientView[]
}
export type PersonalQueueInfo={count:number;limit:number;available:number;paused:boolean;continueOnFailure:boolean}
export type Snapshot = {
  pushCounts?:import('./pushModel').Counts
  personalQueue?:PersonalQueueInfo|null
  update?:UpdateView|null;
  mode:'service'|'demo'|'readonly'; user:string; admin:boolean; paused:boolean;
  tasks:Job[]; gpu:Gpu|null; block:string|null; candidates:ProcessInfo[]|null; monitorCandidates?:ProcessInfo[]|null; usage:Report|null;
  pauseMinutes:number;renewWindowMinutes:number;defaultPauseMinutes:number;defaultRenewWindowMinutes:number
  manualGraceMinutes:number; maxMinutes:number;mail?:MailView|null
}
export type Init = {type:'init'; usageFirst:boolean; machine:string; cwd:string; user:string; demo:boolean; mcpPath?:string|null; installed?:boolean;version?:string;draft?:string;releases?:ReleaseNote[];notices?:NoticeMarkers}
export type Response = {ok:boolean;tasks?:Job[];targets?:import('./pushModel').AgentTarget[];cursor?:string;pushes?:import('./pushModel').Rule[];pushView?:import('./pushModel').Rule;nextOffset?:number;pushCounts?:import('./pushModel').Counts; commandHistory?:string[]; cwd?:string; commandLine?:string; revision?:number; message?:string; code?:string; task?:Job; log?:string; mail?:MailView;update?:UpdateView}
export type Meter = {type:'meter';uuid:string;at:string;load:number}
export type Packet = Init|Meter|{type:'pause-alert';message:string}|{type:'openUsage'}|{type:'prepareUpdate'}|{type:'window';maximized:boolean;nativeDrag:boolean}|{type:'heartbeat'}|{type:'snapshot';data:Snapshot & Response;year?:number;history?:boolean;backfill?:TrendPoint[]|null}|{type:'reply';seq:number;data:Response}
export type Page = 'queue'|'history'|'outside'|'usage'|'monitor'|'performance'|'updates'|'releases'|'agent'|'settings'
export const waiting=(j:Job)=>j.status==='queued'||j.status==='held'
export const inSlot=(j:Job)=>j.status==='running'||j.status==='ready'||j.status==='paused'
export const active=(j:Job)=>waiting(j)||inSlot(j)
export const editableCommand=(j:Job)=>j.mine&&j.kind==='command'&&!j.commandRunning&&(waiting(j)||j.status==='paused')
export const bindable=(j:Job)=>j.mine && j.kind==='manual' && !j.pid && !j.pauseOnTurn && j.status!=='paused' && (inSlot(j)||j.status==='queued')
export const modeLabel=(j:Job)=>j.kind!=='manual'?'命令执行':j.pid?(waiting(j)?'等待认领':'已认领'):'自行启动'
export const shortName=(s:string)=>s?.split('\\').pop()||'未知'
export const statusName:Record<string,string>={
  ready:'待启动',running:'运行中',queued:'排队中',held:'已冻结',paused:'暂停中',succeeded:'已完成',cancelled:'已取消',
  timed_out:'已超时',released:'已释放',failed:'失败',interrupted:'已中断'
}
export const keyOf=(p:ProcessInfo)=>p.pid+'@'+(p.instance||'')
export const processKind=(p:ProcessInfo)=>p.gpuType==='C+G'?'混合':p.gpuType==='G'?'图形':'计算'
export function processes(s:Snapshot) {
  const rows = new Map<string,ProcessInfo>()
  for(const p of [...s.gpu?.outside||[],...s.monitorCandidates||[],...s.candidates||[]]) if(!rows.has(keyOf(p)))rows.set(keyOf(p),p)
  return Array.from(rows.values())
}
export const two=(n:number)=>String(n).padStart(2,'0')
export function countdown(seconds:number){
  const parts=[Math.floor(seconds/60)%60,seconds%60]
  if(seconds>=3600)parts.unshift(Math.floor(seconds/3600))
  return parts.map(two).join(':')
}
export function pauseClock(job:Job,now:number){
  const seconds=job.pauseUntil?Math.max(0,Math.ceil((Date.parse(job.pauseUntil)-now)/1000)):0
  const ready=seconds>0&&seconds<=job.renewWindowMinutes*60
  const tone=seconds<=60?'urgent':ready?'renewable':seconds<=job.pauseMinutes*30?'half':'normal'
  return {seconds,ready,tone,clock:countdown(seconds)}
}
export function resumeHint(j:Job){
  if(j.status==='queued')return '保留排位，轮到时正常启动。'
  if(j.commandRunning)return '将最长运行时间设为 0（无上限），原命令和子进程继续运行。'
  return j.kind==='command'?'立即重新执行已保存的实验命令。':'恢复手动计时，原进程仍在时重新检测空闲。'
}
export function pauseTitle(j:Job){
  if(j.commandRunning)return '已超时，原命令仍在运行'
  if(j.pauseCause==='failed')return '实验失败'+(j.exitCode!=null?' · 退出码 '+j.exitCode:'')
  if(j.pauseCause==='interrupted')return '实验中断，已保留 GPU 名额'
  if(j.pauseCause==='timed_out')return '已超时，已保留 GPU 名额'
  return '已为你保留 GPU 名额'
}
export function pauseHint(j:Job){
  const start=j.status==='queued'?'保留排位，轮到你时才开始倒计时，暂不启动实验。':
    j.kind==='command'?'确认后停止本次执行及子进程。未保存的进度可能丢失，继续时重新执行命令。':
    '立即保留 GPU 名额，暂停空闲检测。请自行控制外部程序。'
  return start+'每轮可保留 '+j.pauseMinutes+' 分钟，最后 '+j.renewWindowMinutes+' 分钟可反复续钟。同一轮再次暂停沿用剩余时间。到期释放名额，任务移至个人队尾冻结，后续实验暂停补位。'
}
export function time(date:string|null,full=false) {
  if(!date)return '—'
  const d=new Date(date)
  return (full?d.getFullYear()+'-':'')+two(d.getMonth()+1)+'-'+two(d.getDate())+' '+two(d.getHours())+':'+two(d.getMinutes())+(full?':'+two(d.getSeconds()):'')
}
export function elapsed(start:string|null,end:string|null,now:number) {
  if(!start)return '—'
  return duration((end?Date.parse(end):now)-Date.parse(start))
}
export function duration(ms:number) {
  const sec=Math.max(0,Math.floor(ms/1000))
  return [Math.floor(sec/3600),Math.floor(sec/60)%60,sec%60].map(two).join(':')
}
// Display scale for the lab RTX 4090. Power can reach amber, only heat can reach red.
export function chipStep(watts:number|null,temperature:number|null){
  const w=Number.isFinite(watts)?Number(watts):0
  const t=Number.isFinite(temperature)?Number(temperature):0
  const warm=Math.max(0,Math.min(1,Math.max((w-90)/210,(t-45)/25)))
  return Math.round(warm*15)+Math.min(15,Math.max(0,Math.floor(t-70)))
}
export const pct=(v:number)=>Math.max(0,Math.min(100,v))
export function driverUtilization(g:Gpu|null){
  const value=g?.nvidiaUtilization??(g?.utilizationSource==='nvidia'?g.utilization:null)
  return value!=null && value>=0 && value<=100?value:null
}
export const memPct=(g:Gpu)=>g.totalMiB>0 && g.usedMiB>=0?pct(g.usedMiB/g.totalMiB*100):-1
export function level(value:number){return value<=0?0:value<3600?1:value<14400?2:value<28800?3:4}
export const iso=(d:Date)=>d.toISOString().slice(0,10)
export const asDay=(s:string)=>new Date(s+'T00:00:00Z')
export const shift=(s:string,n:number)=>iso(new Date(asDay(s).getTime()+n*86400000))
export function calendar(today:string,year:number) {
  const first=year?year+'-01-01':shift(today,-364)
  const last=year?year+'-12-31':today
  const end=last>today?today:last
  const anchor=shift(first,-((asDay(first).getUTCDay()+6)%7))
  const weeks=Math.floor((+asDay(last)- +asDay(anchor))/604800000)+1
  const days=Array.from({length:weeks*7},(_,i)=>shift(anchor,i))
  const months:{week:number;name:string}[]=[]
  days.forEach((date,i)=>{
    if(date<first || date>last || date.slice(8)!=='01')return
    const week=Math.floor(i/7)
    if(week<weeks-1)months.push({week,name:Number(date.slice(5,7))+'月'})
  })
  if(!months.length || months[0].week>=3)months.unshift({week:0,name:Number(first.slice(5,7))+'月'})
  return {first,last,end,weeks,days,months}
}
export function stat(s:number):[string,string] {
  if(s<=0)return ['0','分钟']
  if(s<60)return [s<1?'<1':String(Math.floor(s)),'秒']
  if(s<3600)return [String(Math.floor(s/60)),'分钟']
  return [String(Math.round(s/360)/10),'小时']
}
export function exact(s:number) {
  if(!s)return '0 分钟'
  if(s<1)return '不足 1 秒'
  const n=Math.floor(s), h=Math.floor(n/3600),m=Math.floor(n/60)%60
  return [h?h+' 小时':'',m?m+' 分钟':'',n%60?n%60+' 秒':''].filter(Boolean).join(' ')
}
