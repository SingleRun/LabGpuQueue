import {useEffect,useState} from 'react'
import {ArrowUpCircle,CalendarDays,CheckCircle2,ChevronRight,Clock3,History,Lightbulb,Megaphone,
  ShieldCheck,Tag,X,SquarePen,Timer,CirclePause,Copy,FolderOpen,ScrollText,ArrowUpDown,LockKeyhole,
  Bot,ClipboardList,Sparkles} from 'lucide-react'
import {ReleaseArtwork} from './ReleaseArtwork'
import type {ReleaseNote,UpdateView} from './model'
import {editions,noteContent,releaseTime,rollout,type ReleaseNotice} from './releaseModel'

type Restart={restart:()=>void;disabled:boolean}
export function ReleaseBanner({notice,u,open,dismiss,restart,disabled}:Restart & {
  notice:ReleaseNotice;u:UpdateView;open:()=>void;dismiss:()=>void
}){
  const {version,kind}=notice
  const ready=kind==='ready',done=kind==='completed'
  const info=rollout(u)
  const summary=noteContent(u.notes).summary
  const title=ready?'新版 v'+version+' 已就绪':done?'已更新至 v'+version:
    'v'+version+' '+(kind==='scheduled'?'即将推送':info.label)
  const detail=ready?'重启看板即可使用新版，正在运行的实验不受影响。':
    done?summary||'查看本次更新内容。':
    kind==='scheduled'&&releaseTime(u.due)?releaseTime(u.due)+'（北京时间）'+
      (u.desktopOnly?'仅更新看板，实验和派发照常进行。':'起，等当前实验结束再更新。排队顺序不变。'):
    kind==='waiting'&&!u.desktopOnly?'当前实验不会中断，名额释放后自动更新。仍可继续排队。':info.text
  return <div className="banner release-banner" data-notice={kind} role="status">
    <span className="notice-symbol">{ready?<ArrowUpCircle/>:done?<CheckCircle2/>:<Megaphone/>}</span>
    <div className="notice-body">
      <b>{title}{!ready&&!done&&summary&&<span className="truncate" title={summary}> · {summary}</span>}</b>
      <p className="truncate" title={detail}>{detail}</p>
    </div>
    <button className="link" data-action="open-release" onClick={open}>查看更新内容<ChevronRight/></button>
    {ready?<><button className="link" onClick={dismiss}>稍后</button>
      <button className="btn primary" disabled={disabled} onClick={restart}>立即重启</button></>:
      <button className="icon" data-action="hide-notice" title="收起本次提醒，仍可在版本动态中查看" aria-label="收起本次提醒" onClick={dismiss}><X/></button>}
  </div>
}

const icons=[Sparkles,ClipboardList,Bot]
const topicIcons:Record<string,typeof icons>={
  '1.6.3':[CirclePause,SquarePen,Timer],
  '1.6.2':[FolderOpen,Copy,ScrollText],
  '1.6.1':[ArrowUpDown,History,LockKeyhole],
  '1.6.0':[CirclePause,Timer,LockKeyhole]
}
export function Releases({current,catalog,u,notice,canRestart,restart,disabled,markSeen}:Restart & {
  current:string;catalog:ReleaseNote[];u?:UpdateView|null;notice:ReleaseNotice|null;canRestart:boolean;markSeen:(id:string)=>void
}){
  const list=editions(current,catalog,u)
  const [choice,choose]=useState('')
  const selected=list.find(row=>row.key===choice)??list[0]
  const first=list[0]
  const viewingNotice=!!notice&&!!selected&&selected.key===first.key&&selected.version===notice.version
  const seen=viewingNotice?notice.id:''
  useEffect(()=>{
    if(!seen)return
    const mark=()=>{if(!document.hidden)markSeen(seen)}
    mark()
    document.addEventListener('visibilitychange',mark)
    return ()=>document.removeEventListener('visibilitychange',mark)
  },[seen,markSeen])
  if(!selected)return <div className="panel empty">暂无版本说明</div>
  const {version,upcoming,date,tip}=selected
  const info=upcoming&&u?rollout(u):null
  const ready=canRestart&&!upcoming&&version===u?.desktop
  const isCurrent=!upcoming&&version===current
  const {title,changes}=noteContent(selected.notes)
  const status=info?.label||(ready?'新版已就绪':isCurrent?'当前版本':'已发布')
  const when=info?.when||(date?date.replace(/^(\d+)-(\d+)-(\d+)$/,'$1 年 $2 月 $3 日')+'发布':ready?'重启看板后生效':'')
  const item=(row:typeof selected)=>{
    const brief=noteContent(row.notes).summary
    const time=row.upcoming?(u?.phase==='scheduled'?releaseTime(u.due,true):rollout(u!).label):row.date?.slice(5).replace('-','/')
    return <button key={row.key} data-release={row.key} className="edition" aria-current={selected.key===row.key}
      onClick={()=>choose(row.key)} title={brief||'v'+row.version}>
      <span><strong>v{row.version}</strong>{!row.upcoming&&row.version===current&&<em>当前</em>}<time>{time}</time></span>
      <small className="truncate">{brief||'版本更新'}</small>
    </button>
  }
  return <section className="panel release-page" aria-label="版本动态">
    <div className="edition-list" role="group" aria-label="版本列表">
      {first.upcoming&&<><h2><Clock3/>即将推送</h2>{item(first)}<hr/></>}
      <h2><History/>历史更新</h2>
      {list.filter(row=>!row.upcoming).map(item)}
    </div>
    <article key={selected.key} className="edition-detail" aria-live="polite">
      <div className="edition-hero">
        <ReleaseArtwork upcoming={!!upcoming}/>
        <h2>v{version}<span className={'edition-state '+(upcoming?'upcoming':isCurrent||ready?'current':'')}>
          {upcoming?<Clock3/>:isCurrent||ready?<CheckCircle2/>:<Tag/>}{status}</span></h2>
        <h3>{title}</h3>
        {when&&<div className="edition-date"><CalendarDays/>{when}</div>}
      </div>
      <div className="edition-content">
        <h3>更新内容</h3>
        <div className="edition-points">
          {changes.length===0&&<p className="muted">此版本未附更新说明。</p>}
          {changes.map(({heading,text},i)=>{
            const Icon=(topicIcons[version]??icons)[i]??ClipboardList
            return <div className="edition-point" key={i}>
              <span><Icon/></span><div>{heading&&<strong>{heading}</strong>}<p>{text}</p></div>
            </div>
          })}
        </div>
        {(info||ready||tip)&&<div className="edition-tip">
          {info||ready?<ShieldCheck/>:<Lightbulb/>}
          <div><b>{info?.impact||(ready?'重启看板即可使用新版':'使用提示')}</b>
            <p>{info?.text||(ready?'只重启你的看板，正在运行的实验不受影响。':tip)}</p></div>
          {ready&&<button className="btn primary push" data-action="restart-board" disabled={disabled} onClick={restart}>重启看板</button>}
        </div>}
      </div>
    </article>
  </section>
}
