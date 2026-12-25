import {useLayoutEffect,useRef,useState,useSyncExternalStore} from 'react'
import {CheckCircle2,Clock3,PauseCircle,Pencil,Play,RotateCcw,Snowflake,TimerReset} from 'lucide-react'
import {call,refresh} from './bridge'
import {editableCommand,pauseClock,pauseTitle,resumeHint,type Job,type Snapshot} from './model'
import type {Action} from './Jobs'

// All badges and controls see the same second. No timer runs without a visible countdown.
const clocks=new Set<()=>void>()
let now=Date.now(),timer:number|undefined
const readClock=()=>now
function tick(){
  now=Date.now()
  clocks.forEach(update=>update())
}
function visibility(){
  window.clearInterval(timer)
  if(!document.hidden){tick();timer=window.setInterval(tick,1000)}
}
function subscribe(update:()=>void){
  clocks.add(update)
  if(clocks.size===1){
    document.addEventListener('visibilitychange',visibility)
    visibility()
  }
  return ()=>{
    clocks.delete(update)
    if(!clocks.size){
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange',visibility)
    }
  }
}
function useClock(job:Job){
  return pauseClock(job,useSyncExternalStore(subscribe,readClock))
}
export function PauseBadge({job}:{job:Job}){
  const {clock,tone}=useClock(job)
  return <span className={'badge paused '+tone} title={pauseTitle(job)+'，保留至 '+new Date(job.pauseUntil!).toLocaleTimeString('zh-CN',{hour12:false})}><PauseCircle/>{job.pauseCause==='timed_out'?'超时':job.pauseCause==='failed'?'失败':job.pauseCause==='interrupted'?'中断':'暂停'} {clock}</span>
}

export function Extend({job,act,busy=false,panel=false}:{job:Job;act:Action;busy?:boolean;panel?:boolean}){
  const {ready}=useClock(job)
  return <button className={panel?'btn renew':''} data-action="extend" disabled={busy||!ready}
    title={'最后 '+job.renewWindowMinutes+' 分钟可续钟。每次从原截止时间增加 '+job.pauseMinutes+' 分钟，不限次数。'}
    onClick={()=>act('extend',job)}><TimerReset/>续钟 +{job.pauseMinutes} 分钟</button>
}

export function PausePanel({job,act,busy}:{job:Job;act:Action;busy:boolean}){
  const {clock,seconds,ready,tone}=useClock(job)
  return <section className={'panel reservation '+tone} aria-label="GPU 名额保留中">
    <div className="reserve-row">
      <span className="reserve-symbol"><PauseCircle size={23}/></span>
      <div><h2>{pauseTitle(job)}</h2><p className="truncate" title={job.name}>{job.name}</p></div>
      <div className="push"><strong className="numeric">{clock}</strong>
        <span>{job.extensionCount?'已续钟 '+job.extensionCount+' 次':'剩余时间'}</span></div>
    </div>
    {job.pauseCause&&<p className="reserve-cause">{job.commandRunning?'点击「继续任务」可取消运行时限。倒计时到期仍在运行时，将终止命令及子进程，保留命令并冻结任务。':
      job.kind==='manual'?job.reason:'可查看个人日志、修改命令，再点击「继续任务」重新执行。到期后任务将冻结，命令和日志会保留。'}</p>}
    <div className="reserve-track"><div style={{width:Math.min(100,seconds/(job.pauseMinutes*60)*100)+'%'}}/></div>
    <div className="reserve-foot">
      <p>{!seconds?'正在核对任务状态…':ready?'现在可以续钟。':'最后 '+job.renewWindowMinutes+' 分钟可续钟。'}{!job.pauseCause&&!!seconds&&'到期自动冻结。'}</p>
      <div>
        {job.pauseCause&&job.kind==='command'&&<button className="btn" disabled={busy} onClick={()=>act('details',job)}>个人日志</button>}
        {editableCommand(job)&&<button className="btn" disabled={busy} onClick={()=>act('edit-command',job)}><Pencil/>修改命令</button>}
        <button className="btn" data-action="freeze" disabled={busy||!seconds} onClick={()=>act('freeze',job)} title={job.commandRunning?'确认后停止原命令和子进程，保留命令并释放名额。':'释放 GPU 名额并保留任务。解冻后按个人顺序补入公共队尾。'}><Snowflake/>冻结并释放</button>
        <Extend job={job} act={act} busy={busy} panel/>
        <button className="btn primary" data-action="resume-task" disabled={busy||!seconds} onClick={()=>act('resume-task',job)}
          title={resumeHint(job)}><Play/>继续任务</button>
      </div>
    </div>
  </section>
}

type Policy={pauseMinutes:number;renewWindowMinutes:number;personalLimit:number}
const same=(x:Policy,y:Policy)=>x.pauseMinutes===y.pauseMinutes&&x.renewWindowMinutes===y.renewWindowMinutes&&x.personalLimit===y.personalLimit
export function PauseSettings({state:s,connected,visible}:{state:Snapshot;connected:boolean;visible:boolean}){
  const [duration,setDuration]=useState(String(s.pauseMinutes)),[windowSize,setWindow]=useState(String(s.renewWindowMinutes))
  const [personalLimit,setPersonalLimit]=useState(String(s.personalQueue?.limit||50))
  const [busy,setBusy]=useState(false),[error,setError]=useState('')
  const saved=useRef<Policy>({pauseMinutes:s.pauseMinutes,renewWindowMinutes:s.renewWindowMinutes,personalLimit:Number(s.personalQueue?.limit||50)})
  const writing=useRef(false),pending=useRef<Policy|null>(null)
  const previous=useRef<Policy>(saved.current)
  const valid=(a:string,b:string,c:string)=>/^\d+$/.test(a)&&/^\d+$/.test(b)&&/^\d+$/.test(c)&&+a>=1&&+a<=1440&&+b>=1&&+b<=+a&&+c>=1&&+c<=200
  const invalid=!valid(duration,windowSize,personalLimit)
  useLayoutEffect(()=>{
    const latest={pauseMinutes:s.pauseMinutes,renewWindowMinutes:s.renewWindowMinutes,personalLimit:s.personalQueue?.limit||50}
    if(same(previous.current,latest))return
    previous.current=latest
    // Native refreshes are serialized. A snapshot already on the way must
    // never replace the local draft while its write or a follow-up is pending.
    if(writing.current||pending.current||error||invalid||same(saved.current,latest))return
    saved.current=latest
    setDuration(String(latest.pauseMinutes));setWindow(String(latest.renewWindowMinutes));setPersonalLimit(String(latest.personalLimit))
  },[s.pauseMinutes,s.renewWindowMinutes,s.personalQueue?.limit,error,invalid])
  // Never rely on a timer or a page-unload callback to persist an edit.
  async function change(a:string,b:string,c=personalLimit){
    setDuration(a);setWindow(b);setPersonalLimit(c)
    pending.current=valid(a,b,c)?{pauseMinutes:+a,renewWindowMinutes:+b,personalLimit:+c}:null
    if(writing.current||!pending.current)return
    setBusy(true);setError('');writing.current=true
    try{
      while(pending.current){
        const next:Policy=pending.current
        pending.current=null
        if(same(next,saved.current))continue
        await call('set-pause-policy',{...next,previousPauseMinutes:saved.current.pauseMinutes,
          previousRenewWindowMinutes:saved.current.renewWindowMinutes,previousPersonalLimit:saved.current.personalLimit})
        saved.current=next
      }
    }catch(e){pending.current=null;setError((e as Error).message);refresh()}
    finally{writing.current=false;setBusy(false)}
  }
  function reload(){
    setError('');setDuration(String(s.pauseMinutes));setWindow(String(s.renewWindowMinutes));setPersonalLimit(String(s.personalQueue?.limit||50))
    saved.current={pauseMinutes:s.pauseMinutes,renewWindowMinutes:s.renewWindowMinutes,personalLimit:Number(s.personalQueue?.limit||50)}
  }
  if(!visible)return null
  return <section className="panel pause-settings">
    <div className="panel-title"><Clock3/><h2>暂停任务与个人队列</h2><span className="push">适用于所有用户</span></div>
    <label><div><b>GPU 名额保留时长</b><p>轮到暂停的任务后开始倒计时，每次续钟也增加这段时间。</p></div>
      <span><input type="number" name="pauseMinutes" min={1} max={1440} disabled={!connected}
        value={duration} onChange={e=>change(e.target.value,windowSize)}/> 分钟</span></label>
    <label><div><b>允许续钟的剩余时间</b><p>进入最后这段时间才可以手动续钟，次数不限。</p></div>
      <span><input type="number" name="renewWindowMinutes" min={1} max={+duration} disabled={!connected}
        value={windowSize} onChange={e=>change(duration,e.target.value,personalLimit)}/> 分钟</span></label>
    <label><div><b>每个账号的个人队列上限</b><p>含冻结任务。公共排位和正在运行的任务不计入这里。</p></div>
      <span><input type="number" name="personalLimit" min={1} max={200} disabled={!connected}
        value={personalLimit} onChange={e=>change(duration,windowSize,e.target.value)}/> 项</span></label>
    <div className="policy-preview">
      <div><span>{invalid?'获得 GPU 名额':'保留 '+duration+' 分钟'}</span><span>{invalid?'到期冻结':'最后 '+windowSize+' 分钟可续钟'}</span></div>
      <div className="policy-track"><i style={{width:(invalid?0:+windowSize/+duration*100)+'%'}}/></div>
      <p>设置自动保存，下一轮保留时生效。已开始的倒计时沿用原规则，到期后任务自动冻结。</p>
    </div>
    <div className="policy-save">
      {invalid?<span role="alert">保留时长为 1 至 1440 分钟，续钟窗口为 1 分钟至保留时长，个人队列上限为 1 至 200 项。请填写整数。</span>:
        error?<span role="alert">{error} <button className="link" onClick={reload}>重新读取</button></span>:
        <span role="status"><CheckCircle2 size={16}/>{busy?'正在保存…':'设置已保存'}</span>}
      <button className="btn push" disabled={busy||!connected} onClick={()=>change(String(s.defaultPauseMinutes),String(s.defaultRenewWindowMinutes),'50')}><RotateCcw/>恢复默认</button>
    </div>
  </section>
}
