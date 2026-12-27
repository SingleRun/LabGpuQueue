import {useEffect,useLayoutEffect,useRef,useState,type ReactNode} from 'react'
import {Activity,ArrowDownToLine,Bot, Check,ChevronLeft,ChevronRight, CircleAlert, CircleCheck, CirclePause, CircleX, Clock3, Copy, Ellipsis, FileText, History, Inbox, Link2, ListOrdered, Monitor, Pause, Pencil, Play, Snowflake, Search, SquareTerminal, Trash2, X, Plus} from 'lucide-react'
import {Extend,PauseBadge} from './Pause'
import {PersonalQueue} from './PersonalQueue'
import {active,bindable,duration,editableCommand,elapsed,inSlot,keyOf,modeLabel,pauseHint,resumeHint,processes,processKind,shortName,statusName,time,waiting,type Job,type ProcessInfo,type Snapshot} from './model'

export type Action=(op:string,job:Job)=>void
export function Avatar({user}:{user:string}){
  const name=shortName(user)
  const hash=Array.from(name).reduce((h,c)=>h*7%241+c.charCodeAt(0),0)
  return <span className={'avatar v'+hash%6} title={user}>{Array.from(name)[0]?.toUpperCase()}</span>
}
export function Status({job:j}:{job:Job}){
  if(j.status==='paused')return <PauseBadge job={j}/>
  if(j.status==='queued'&&j.personal)return <span className="badge queued"><Clock3/>个人队列 #{j.personalPosition}{j.pauseOnTurn?' · 轮到时暂停':''}</span>
  if(j.status==='queued'&&j.pauseOnTurn)return <span className="badge held" title="已暂停自动执行，轮到时开始保留 GPU 名额"><CirclePause/>已暂停 #{j.position}</span>
  const Icon=j.status==='running'?Activity:j.status==='ready'?Play:j.status==='held'?Snowflake:
      j.status==='queued'?Clock3:j.status==='succeeded'||j.status==='released'?CircleCheck:
      j.status==='cancelled'?CircleX:CircleAlert
  return <span className={'badge '+j.status}><Icon/>{j.status==='queued'?'排队 #'+j.position:statusName[j.status]||j.status}</span>
}
export function Empty({title,children,history=false}:{title:string;children?:ReactNode;history?:boolean}){
  const Icon=history?History:Inbox
  return <div className="empty"><span><Icon size={27}/></span><b>{title}</b>{children}</div>
}
export function Actions({job:j,admin,act}:{job:Job;admin:boolean;act:Action}){
  const reserved=j.status==='paused'
  const manualSlot=j.mine&&j.kind==='manual'&&inSlot(j)&&!reserved
  const canPause=j.mine&&(j.status==='queued'||j.status==='running'||j.status==='ready')&&!j.pauseOnTurn&&!!j.pauseMinutes
  return <>
    <button onClick={()=>act('details',j)}><FileText/>{j.mine&&j.kind==='command'?'个人日志':'实验详情'}</button>
    <button onClick={()=>act('copy',j)}><Copy/>复制编号</button>
    {editableCommand(j)&&<button data-action="edit-command" onClick={()=>act('edit-command',j)}><Pencil/>修改命令</button>}
    {canPause&&<button data-action="pause-task" title={pauseHint(j)} onClick={()=>act('pause-task',j)}><Pause/>暂停任务</button>}
    {j.mine&&(reserved||j.pauseOnTurn)&&<button data-action="resume-task" title={resumeHint(j)} onClick={()=>act('resume-task',j)}><Play/>继续任务</button>}
    {j.mine&&reserved&&<Extend job={j} act={act}/>}
    {j.mine&&(j.status==='queued'||j.status==='held')&&<button onClick={()=>act('move-last',j)}><ArrowDownToLine/>{j.personal?'移到个人队尾':'移到队尾'}</button>}
    {j.mine&&(j.status==='queued'||reserved)&&<button data-action="freeze" title={j.commandRunning?'确认后停止原命令和子进程，保留命令并释放名额。':'保留实验设置，退出调度。后续实验可继续补位。'} onClick={()=>act('freeze',j)}><Snowflake/>{reserved?'冻结并释放':'冻结任务'}</button>}
    {j.mine&&j.status==='held'&&<button data-action="unfreeze" title="按个人队列顺序等待补位，进入公共队列后从队尾排队。" onClick={()=>act('unfreeze',j)}><Play/>解冻任务</button>}
    {bindable(j)&& <button onClick={()=>act('adopt',j)}><Link2/>认领进程</button>}
    {manualSlot&&j.status==='ready'&&<button onClick={()=>act('start',j)}><Play/>确认开始</button>}
    {manualSlot&&<button onClick={()=>act('finish',j)}><Check/>释放名额</button>}
    {active(j)&&!manualSlot&&(j.mine||admin)&&<button className="negative" onClick={()=>act('cancel',j)}><Trash2/>取消任务</button>}
  </>
}

export function JobTime({job:j}:{job:Job}){
  const [now,setNow]=useState(Date.now)
  useEffect(()=>{
    if(j.status!=='running'&&!j.commandRunning)return
    const id=setInterval(()=>{if(!document.hidden)setNow(Date.now())},1000)
    return ()=>clearInterval(id)
  },[j.status,j.commandRunning])
  if(j.previousRunMs||j.runSince){
    const total=(j.previousRunMs||0)+(j.runSince?Math.max(0,now-Date.parse(j.runSince)):0)
    return <>{duration(total)}</>
  }
  return <>{active(j)&&j.status!=='running'?'—':elapsed(j.startedAt,j.endedAt,now)}</>
}
export function Jobs({state:s,history=false,act,openGuide,openBatch,openPush,connected}:{state:Snapshot;history?:boolean;act:Action;openGuide:()=>void;openBatch:()=>void;openPush:()=>void;connected:boolean}){
  const [index,setIndex]=useState(0)
  const [filter,change]=useState('')
  const [mine,setMine]=useState(false)
  const [menu,open]=useState<{id:string;y:number;x:number}|null>(null)
  const list=s.tasks.filter(j=>history?!active(j):active(j)&&!j.personal)
  const personal=history?[]:s.tasks.filter(j=>j.mine&&j.personal&&waiting(j))
  const rows=list.filter(j=>(!mine || j.mine)&&[j.name,j.user,j.id].join(' ').toLowerCase().includes(filter.trim().toLowerCase()))
  const size=20, pages=history?Math.max(1,Math.ceil(rows.length/size)):1, current=Math.min(index,pages-1)
  const shown=history?rows.slice(current*size,(current+1)*size):rows
  const box=useRef<HTMLDivElement>(null)
  const selected=shown.find(j=>j.id===menu?.id)??personal.find(j=>j.id===menu?.id)
  useLayoutEffect(()=>{
    const el=box.current
    if(!el||!menu)return
    const height=el.offsetHeight
    const y=menu.y+height+8<=innerHeight?menu.y:menu.y-height-40
    el.style.left=Math.max(8,Math.min(innerWidth-el.offsetWidth-8,menu.x-el.offsetWidth))+'px'
    el.style.top=Math.max(8,Math.min(innerHeight-height-8,y))+'px'
  },[menu,selected?.status,selected?.pauseOnTurn,selected?.commandRunning])
  useEffect(()=>{
    if(!menu)return
    if(!selected){open(null);return}
    const hide=(e:Event)=>{if(!(e.target instanceof Node)||!box.current?.contains(e.target))open(null)}
    const key=(e:KeyboardEvent)=>{if(e.key==='Escape')open(null)}
    window.addEventListener('pointerdown',hide)
    window.addEventListener('keydown',key)
    window.addEventListener('resize',hide)
    window.addEventListener('scroll',hide,true)
    box.current?.querySelector('button')?.focus({preventScroll:true})
    return ()=>{window.removeEventListener('pointerdown',hide);window.removeEventListener('keydown',key);window.removeEventListener('resize',hide);window.removeEventListener('scroll',hide,true)}
  },[menu,selected?.id])
  return <><section className="panel jobs">
    <div className="panel-title">
      <h2>{history?'已结束的实验':'公共队列'}</h2><span className="count">{history?rows.length:list.filter(j=>j.status==='queued').length+' 人等待'}</span>
      {!history&&<button className="link agent-link" data-action="open-agent" onClick={openGuide}><Bot/>让 Agent 帮我排队</button>}
      {!history&&s.personalQueue&&<button className="link" data-action="batch-submit" disabled={!connected||!s.personalQueue.available}
        onClick={openBatch}><Plus/>批量提交</button>}
      {!history&&s.personalQueue&&(s.personalQueue.paused||personal.length>0)&&
        <button className={'link my-queue-link'+(s.personalQueue.paused?' stopped':'')} data-action="jump-personal"
          onClick={()=>document.getElementById('personal-queue')?.scrollIntoView({block:'start'})}>
          <ArrowDownToLine/>{s.personalQueue.paused?'补位已暂停':'我的队列 '+personal.length}</button>}
      {history&&<label className="search"><Search size={16}/><input value={filter} onChange={e=>{change(e.target.value);setIndex(0)}} placeholder="搜索名称、用户或编号" aria-label="搜索历史记录"/>{filter&&<button aria-label="清空搜索" onClick={()=>{change('');setIndex(0)}}><X size={14}/></button>}</label>}
      <div className="segments push"><button aria-pressed={!mine} onClick={()=>{setMine(false);setIndex(0)}}>全部</button><button aria-pressed={mine} onClick={()=>{setMine(true);setIndex(0)}}>只看我的</button></div>
    </div>
    {pages>1&&<div className="pagination"><span>{current*size+1}–{current*size+shown.length} / {rows.length}</span>
      <button className="icon tiny" disabled={!current} aria-label="上一页" onClick={()=>setIndex(current-1)}><ChevronLeft/></button>
      <span>{current+1} / {pages}</span>
      <button className="icon tiny" disabled={current===pages-1} aria-label="下一页" onClick={()=>setIndex(current+1)}><ChevronRight/></button></div>}
    {rows.length?<table className="jobs-table"><thead><tr>
      <th>实验名称</th><th>提交者</th><th>状态</th><th className="kind">启动方式</th><th className="submitted">提交时间</th><th>运行时长</th><th aria-label="操作"/>
    </tr></thead><tbody>{shown.map(j=>{
      const Icon=j.kind==='command'?SquareTerminal:j.pid?Link2:Monitor
      return <tr key={j.id} data-job={j.id} data-status={j.status} onClick={()=>act('details',j)} className={menu?.id===j.id?'chosen':''}>
        <td><button className="job-name" title={j.name+' · '+j.id}><span className={'tile '+(j.kind==='command'?'blue':j.pid?'teal':'purple')}><Icon size={18}/></span><span className="truncate">{j.name}</span></button></td>
        <td><span className="owner" title={j.user}><Avatar user={j.user}/><span className="truncate">{shortName(j.user)}</span>{j.mine&&<small>我</small>}</span></td>
        <td><Status job={j}/></td><td className="kind">{modeLabel(j)}</td>
        <td className="submitted numeric" title={time(j.submittedAt,true)}>{time(j.submittedAt)}</td>
        <td className={'numeric '+(j.status==='running'||j.commandRunning?'live-time':'')}><JobTime job={j}/></td>
        <td><button className="icon tiny" data-menu={j.id} aria-label={j.name+' 的操作'} aria-expanded={menu?.id===j.id} onClick={e=>{
          e.stopPropagation()
          const r=e.currentTarget.getBoundingClientRect()
          open({id:j.id,x:r.right,y:r.bottom+5})
        }}><Ellipsis size={19}/></button></td>
      </tr>
    })}</tbody></table>:<Empty title={filter?'没有匹配的实验':mine?'暂无我的实验':history?'还没有历史记录':'当前队列为空'} history={history}>
      <p>{filter?'试试其他名称、用户或编号。':history?'已结束的任务会保留在这里。':'点击右上角的「提交实验」开始排队。'}</p>
    </Empty>}
    <div className="table-note">{history?<History/>:<ListOrdered/>}{history?'保留最近 150 条结束记录。点击实验名称查看详情。':'每人最多占一个公共排位或 GPU 名额，其他人的个人队列不会占用你的排位。'}{s.pushCounts&&<button className="link push" disabled={!connected} data-action="push-group" onClick={openPush}><Bot/>创建推送组</button>}</div>
  </section>
    {!history&&s.personalQueue&&<PersonalQueue info={s.personalQueue} rows={personal} act={act} connected={connected}
      menuId={menu?.id} openMenu={(j,b)=>open({id:j.id,x:b.right,y:b.bottom+5})}/>}
    {menu&&selected&&<div className="menu" role="group" aria-label="任务操作" ref={box}>
      <Actions job={selected} admin={s.admin} act={(a,j)=>{open(null);act(a,j)}}/></div>}
  </>
}
export function Outside({state:s,claim}:{state:Snapshot;claim:(p:ProcessInfo)=>void}){
  const rows=processes(s), g=s.gpu,local=s.mode==='readonly'
  const sustained=new Set(g?.outside.map(keyOf))
  const candidateCount=rows.length-sustained.size
  return <section className="panel outside">
    <div className="panel-title"><h2>{local?'持续计算进程':'队列外计算'}</h2>
      <span className="count">{sustained.size}</span>
      {candidateCount>0&&<span className="subtle">候选 {candidateCount}</span>}
      <span className="subtle push">{g?.averagePercent!=null&&<>整卡 {g.windowSeconds} 秒均值 {g.averagePercent}%　·　</>}60 秒进程均值 ≥ {g?.thresholdPercent||10}%</span></div>
    {rows.length?<table><thead><tr><th>用户</th><th>进程</th><th>PID</th><th>会话</th><th>进程均值</th><th>状态</th>{!local&&<th/>}</tr></thead>
    <tbody>{rows.map(p=>{
      const warning=sustained.has(keyOf(p))
      const mine=s.candidates?.some(a=>keyOf(a)===keyOf(p))
      const pending=s.tasks.some(j=>waiting(j)&&j.kind==='manual'&&j.pid===p.pid)
      const hint=p.candidateReason==='no_counter'?'暂时没有可用的进程计数器':
        p.candidateReason==='below_threshold'?'进程均值尚未达到 '+g?.thresholdPercent+'%':
        '观察窗口已采集 '+(p.observedSeconds||0)+' / 60 秒'
      const extra=!warning&&!pending&&mine&&(p.gpuType==='C+G'||p.gpuType==='G')
      const candidate=!warning&&!pending&&!extra
      return <tr key={keyOf(p)} data-process={warning?'sustained':pending?'pending':'candidate'}><td><span className="owner" title={p.user+(p.attribution==='session'?'（按会话推定）':'')}><Avatar user={p.user}/><span className="truncate">{shortName(p.user)}</span></span></td>
        <td title={p.program} className="truncate">{p.program}</td><td>{p.pid}</td><td>{p.sessionId}</td>
        <td title={candidate||p.candidateReason==='warming_up'?hint:undefined}>{p.averagePercent!=null?p.averagePercent.toFixed(2)+'%':'—'}</td>
        <td><span title={candidate?hint:undefined} className={'badge '+(warning?(local?'running':'alert'):candidate?'queued':'neutral')}>
          {warning?(local?'持续计算':'疑似队列外'):pending?'待认领':extra?processKind(p)+' · 可认领':'候选持续计算进程'}
        </span></td>
        {!local&&<td>{mine?<button className="link" onClick={()=>claim(p)}>认领进程<ChevronRight size={14}/></button>:'—'}</td>}</tr>
    })}</tbody></table>:<Empty title={g?.error?'GPU 监测不可用':g?.observing?'正在收集计算样本':local?'未检测到持续计算':'暂无队列外计算'}>
      <p>{g?.error||g?.counterWarning||(g?.observing?'需要完整的 60 秒观察窗口，已发现 '+g.observing+' 个候选进程。':'没有达到平均占用阈值的计算进程。')}</p>
    </Empty>}
    <div className="table-note"><Activity/>{local?(candidateCount?'悬停候选标签可查看原因。':'本机只读监测，未核对共享队列。'):'本人单进程最近 60 秒 GPU 均值 ≥ '+(g?.thresholdPercent||10)+'% 才能认领。'}同一账号的进程分别计算。</div>
  </section>
}
