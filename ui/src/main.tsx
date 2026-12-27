import {useCallback,useEffect,useLayoutEffect,useRef,useState,useImperativeHandle,type Ref} from 'react'
import {createRoot} from 'react-dom/client'
import {Gauge,Activity,ArrowRight,Check,ChevronsDown,Clock3,CircleAlert,History,Info,Layers3,Link2,ListOrdered,Mail,Moon,Pause,Play,Plus,RefreshCw,Server,Sun,TriangleAlert,X,ChartNoAxesColumn,PanelLeftClose,PanelLeftOpen} from 'lucide-react'
import {call,connect,frameColors,markRelease,refresh,view,restored} from './bridge'
import {ArrowUpCircle,Bot,Megaphone,SlidersHorizontal} from 'lucide-react'
import {PausePanel,PauseSettings} from './Pause'
import {AgentPage,ExistingGroup} from './Push'
import {AgentGuide} from './AgentGuide'
import {Updates} from './Updates'
import {ReleaseBanner,Releases} from './Releases'
import {releaseNotice} from './releaseModel'
import {FrameState,WindowButtons,WindowStrip,dragFallback} from './WindowFrame'
import {updateReading} from './telemetry'
import {active,bindable,processes,shortName,waiting,type Init,type Job,type Page,type Snapshot} from './model'
import {Brand,Device,Trend} from './Device'
import {Avatar,Jobs,Outside} from './Jobs'
import {Usage} from './Usage'
import {Performance} from './Analysis'
import {BatchSubmit,Confirm,Details,EditCommand,Submit,MailDialog,type SubmitOptions,type SubmitDraft} from './Dialogs'
import './style.css'
import './updates.css'
import './releases.css'
import './agent.css'
import './pause.css'
import './personalQueue.css'
import './push.css'

const titles:Record<Page,string>={queue:'当前队列',history:'历史记录',outside:'队列外计算',usage:'我的用量',monitor:'实时监测',performance:'性能分析',updates:'系统更新',releases:'版本动态',agent:'Agent 接入',settings:'调度设置'}
const icons={queue:ListOrdered,history:History,outside:TriangleAlert,usage:ChartNoAxesColumn,monitor:Activity,performance:Gauge,updates:ArrowUpCircle,releases:Megaphone,agent:Bot,settings:SlidersHorizontal}
type Overlay={kind:'submit';options:SubmitOptions}|{kind:'detail'|'edit-command';job:Job}|{kind:'confirm';op:string;job:Job}|{kind:'mail'|'push'}
type Message={text:string;alert?:boolean}
type ClockHandle={mark:()=>void}
const clock=()=>new Date().toLocaleTimeString('zh-CN',{hour12:false})
function UpdateClock({connected,ref}:{connected:boolean;ref:Ref<ClockHandle>}){
  const [updated,setUpdated]=useState(clock)
  useImperativeHandle(ref,()=>({mark:()=>setUpdated(clock())}),[])
  return <span className="last-update" title="每 3 秒自动刷新">{connected?'更新于 '+updated:'正在重连'}</span>
}
function App(){
  const [init,setInit]=useState<Init>()
  const [state,setState]=useState<Snapshot>()
  const [failure,setFailure]=useState('')
  const [page,setPage]=useState<Page>('queue')
  const [overlay,setOverlay]=useState<Overlay|null>(null)
  const [busy,setBusy]=useState(false)
  const [refreshing,spin]=useState(false)
  const refreshTimer=useRef<number|undefined>(undefined)
  const [year,setYear]=useState(0)
  const [loadedYear,setLoadedYear]=useState(0)
  const [historyReady,setHistoryReady]=useState(false)
  const stamp=useRef<ClockHandle>(null)
  const [message,notify]=useState<Message>()
  const [dark,setDark]=useState(()=>localStorage.getItem('appearance')!=='light')
  const [compact,toggle]=useState(false)
  const [later,snooze]=useState('')
  const [seen,setSeen]=useState('')
  const [hiddenNotice,setHiddenNotice]=useState('')
  const markSeen=useCallback((id:string)=>{
    if(!overlay&&id!==seen){setSeen(id);markRelease('seen',id)}
  },[seen,overlay])
  const draftRef=useRef<SubmitDraft|null>(null)
  const saveDraft=useCallback((value:SubmitDraft|null)=>{draftRef.current=value},[])
  const restartRef=useRef<()=>void>(()=>{})
  const restarting=useRef(false)
  const pendingRestore=useRef(false)
  async function restart(){
    const draft=draftRef.current
    if((document.querySelector('dialog[open]')&&overlay?.kind!=='submit')||busy||restarting.current||!init?.installed||overlay?.kind==='mail'||overlay?.kind==='confirm'||overlay?.kind==='edit-command'||
       (overlay?.kind==='submit'&&!draft))return
    restarting.current=true
    try{
      const submit=overlay?.kind==='submit'?{...overlay.options,draft}:undefined
      await call('update-restart',{draft:JSON.stringify({page,compact,year,submit})})
    }catch(e){notify({text:(e as Error).message,alert:true});restarting.current=false}
  }
  restartRef.current=restart
  const [frame,setFrame]=useState({maximized:false,nativeDrag:true})
  const drag=dragFallback(frame)
  const sidebar=useRef<HTMLElement>(null)
  const readyToShow=!!init&&!!state
  const lastReady=useRef('')
  const lastReport=useRef<Snapshot['usage']>(null)
  const lastReportJson=useRef('')
  const close=()=>{saveDraft(null);setOverlay(null)}
  useLayoutEffect(()=>{
    document.documentElement.dataset.theme=dark?'dark':'light'
    localStorage.setItem('appearance',dark?'dark':'light')
  },[dark])
  useLayoutEffect(()=>{
    const bar=sidebar.current
    if(!bar){frameColors(dark,0);return}
    let last=-1
    const matchEdge=()=>{
      const width=Math.round(bar.getBoundingClientRect().width*window.devicePixelRatio)
      if(width!==last){last=width;frameColors(dark,width)}
    }
    matchEdge()
    const observer=new ResizeObserver(matchEdge)
    observer.observe(bar)
    return ()=>observer.disconnect()
  },[dark,readyToShow])
  useEffect(()=>{
    try{
      return connect(packet=>{
        if(packet.type==='pause-alert'){notify({text:packet.message});return}
        if(packet.type==='meter'){updateReading(packet);return}
        if(packet.type==='openUsage'){setPage('usage');document.querySelector('main')?.scrollTo(0,0);return}
        if(packet.type==='window'){setFrame(packet);return}
        if(packet.type==='prepareUpdate'){restartRef.current();return}
        if(packet.type==='init'){
          setInit({...packet,draft:undefined})
          setSeen(packet.notices?.seen||'')
          setHiddenNotice(packet.notices?.hidden||'')
          if(packet.draft){
            try{
              const saved=JSON.parse(packet.draft)
              if(Object.hasOwn(titles,saved.page))setPage(saved.page)
              toggle(saved.compact===true);setYear(Number(saved.year)||0)
              if(saved.submit?.draft)setOverlay({kind:'submit',options:saved.submit})
              pendingRestore.current=true
            }catch{notify({text:'未能读取旧窗口的草稿。',alert:true})}
          }
          if(packet.usageFirst)setPage('usage')
          return
        }
        spin(false)
        if(packet.type==='heartbeat'){stamp.current?.mark();return}
        const s=packet.data
        if(!s.ok){updateReading(null);setFailure(s.message||'无法连接本机调度服务。');return}
        updateReading(s.mode==='demo'?null:s.gpu,packet.backfill)
        if(s.usage){
          const signature=JSON.stringify(s.usage)
          if(signature===lastReportJson.current)s.usage=lastReport.current
          else{lastReportJson.current=signature;lastReport.current=s.usage}
        }else{lastReportJson.current='';lastReport.current=null}
        setHistoryReady(packet.history??true)
        setLoadedYear(packet.year??0)
        setFailure('');setState(s);stamp.current?.mark()
        const ready=s.tasks.find(j=>j.mine&&j.status==='ready')
        if(ready&&lastReady.current!==ready.id){
          lastReady.current=ready.id
          notify({text:'轮到你的实验了，请自行启动并认领进程。'})
          if(!document.querySelector('dialog[open]'))setPage('queue')
        }
        setPage(p=>s.mode==='readonly'?(p==='usage'||p==='performance'||p==='agent'||p==='releases'?p:'monitor'):(p==='monitor'?'queue':p))
      })
    }catch(e){setFailure((e as Error).message)}
  },[])
  useEffect(()=>{if(readyToShow&&pendingRestore.current){pendingRestore.current=false;restored()}},[readyToShow])
  const dataPage=page==='usage'?'usage':page==='history'||overlay?.kind==='detail'?'history':page==='performance'||page==='updates'||page==='releases'||page==='agent'?page:'other'
  useEffect(()=>{if(init)view(dataPage,year)},[dataPage,year,init])
  useEffect(()=>{
    if(!message)return
    const timer=setTimeout(()=>notify(undefined),message.alert?6200:3100)
    return ()=>clearTimeout(timer)
  },[message])
  useEffect(()=>{
    const keys=(e:KeyboardEvent)=>{
      if(e.key==='F5'||(e.ctrlKey&&e.key.toLowerCase()==='r')){e.preventDefault();refresh()}
      if(!overlay&&!document.querySelector('dialog[open]')&&e.ctrlKey&&e.key>='1'&&e.key<='5'){
        const btn=document.querySelectorAll<HTMLButtonElement>('nav button')[+e.key-1]
        if(btn){e.preventDefault();btn.click()}
      }
    }
    window.addEventListener('keydown',keys)
    return ()=>window.removeEventListener('keydown',keys)
  },[overlay])
  useEffect(()=>()=>clearTimeout(refreshTimer.current),[])
  if(!init||!state)return <FrameState.Provider value={frame}><WindowStrip/><div className="loading"><Brand/><strong>实验室GPU排队</strong>
    {failure?<><p>{failure}</p><button className="btn" onClick={()=>refresh()}><RefreshCw/>重新连接</button></>:<span>正在读取设备与队列…</span>}</div></FrameState.Provider>
  const s=state,local=s.mode==='readonly',demo=s.mode==='demo'
  const mine=s.tasks.find(j=>j.mine&&waiting(j))
  const full=s.personalQueue?s.personalQueue.available===0:!!mine
  const ready=s.tasks.find(j=>j.mine&&j.status==='ready')
  const manual=s.tasks.find(j=>j.mine&&j.kind==='manual'&&j.status==='running'&&!j.pid)
  const reserved=s.tasks.find(j=>j.mine&&j.status==='paused')
  const settings=s.admin&&!local&&!!s.pauseMinutes
  const alerts=s.gpu?.outside||[]
  const hasCompute=!!(alerts.length||s.monitorCandidates?.length)
  const connected=!failure
  const navigation:Page[]=local?['monitor','performance','usage']:['queue','history','outside','usage']
  const u=s.update
  const canManage=!!(s.admin&&u?.managed&&init.installed&&!local&&!demo)
  const canRestart=!!(init.installed&&u?.managed&&u.restart&&!local&&!demo)
  const upgrade=canRestart&&u?.desktop!==later
  const current=init.version||u?.client||u?.desktop||''
  const notice=local||demo?null:releaseNotice(u,!!init.installed)
  const unread=!!notice&&notice.id!==seen
  const showNotice=notice&&page!=='releases'&&page!=='updates'&&notice.id!==hiddenNotice&&
    (notice.kind==='ready'?upgrade:notice.kind!=='completed'||unread)
  const showingWait=showNotice&&notice?.kind==='waiting'&&u?.waitingForIdle
  function dismissNotice(){
    if(!notice)return
    if(notice.kind==='ready')snooze(notice.version)
    else{setHiddenNotice(notice.id);markRelease('hidden',notice.id)}
  }
  if(!local&&!demo)navigation.splice(3,0,'performance')
  function go(p:Page){setPage(p);document.querySelector('main')?.scrollTo(0,0)}
  function submit(options:SubmitOptions={}){saveDraft(null);setOverlay({kind:'submit',options})}
  async function execute(op:string,j?:Job){
    if(busy)return
    setBusy(true)
    try {
      const r=await call(op,j?{id:j.id,expectedAttempt:j.attempt,expectedPauseUntil:j.pauseUntil,expectedPersonal:j.personal,
        expectedCommandRunning:j.commandRunning,confirmStop:(op==='pause-task'&&j.status==='running'&&j.kind==='command')||(op==='freeze'&&j.commandRunning)}:{})
      if(op!=='copy')close()
      const feedback:Record<string,string>={copy:'任务编号已复制','move-last':'任务已移到队尾',pause:'已暂停后续派发，运行中的实验不受影响',resume:'已恢复派发',cancel:'已取消任务',finish:'名额已释放',start:'已开始计时，结束后请释放名额'}
      notify({text:r.message||feedback[op]||'已更新'})
    }catch(e){
      close()
      notify({text:(e as Error).message,alert:true})
    }finally{setBusy(false)}
  }
  function act(op:string,j:Job){
    if(op==='details'){setOverlay({kind:'detail',job:j});return}
    if(op==='edit-command'){setOverlay({kind:'edit-command',job:j});return}
    if(op==='adopt'){submit({job:j});return}
    if(['start','cancel','finish'].includes(op)||(op==='freeze'&&j.commandRunning)||(op==='pause-task'&&j.status==='running'&&j.kind==='command')){setOverlay({kind:'confirm',op,job:j});return}
    void execute(op,j)
  }
  const user=s.user||init.user
  const isQueue=page==='queue'
  const badgeCounts:Partial<Record<Page,number>>={queue:s.tasks.filter(j=>active(j)&&!j.personal).length,outside:processes(s).length}
  const role=demo?'个人体验':local?'本机只读':s.admin?'管理员':'实验室成员'
  return <FrameState.Provider value={frame}><div className={'app'+(compact?' collapsed':'')} data-mode={s.mode} data-page={page}>
    <aside ref={sidebar}>
      <div className="brand-lockup" onMouseDown={drag}><Brand/><strong>实验室GPU排队</strong></div>
      <nav aria-label="视图">
        {navigation.map((id,i)=>{
          const Icon=icons[id],count=badgeCounts[id]
          return <div key={id}>{(i===0||id==='usage')&&<div className="nav-section">{id==='usage'?'个人':'工作区'}</div>}
            <button aria-current={page===id?'page':undefined} data-nav={id} title={titles[id]+'  Ctrl+'+(i+1)} onClick={()=>go(id)}><Icon/>
              <span>{titles[id]}</span>{!!count&&<small className={id==='outside'&&alerts.length?'warn-count':''}>{count}</small>}
            </button></div>
        })}
        <button data-action="mail" title="邮件提醒" aria-label="邮件提醒" onClick={()=>setOverlay({kind:'mail'})}><Mail/><span>邮件提醒</span></button>
        <button data-nav="agent" aria-current={page==='agent'?'page':undefined} title="Agent 接入 · MCP 使用指南" aria-label="Agent 接入 · MCP 使用指南" onClick={()=>go('agent')}><Bot/><span>Agent 接入</span>{s.pushCounts?.attention?<small className="warn-count">{s.pushCounts.attention}</small>:<small>MCP</small>}</button>
        <button data-nav="releases" aria-current={page==='releases'?'page':undefined} title={unread?'版本动态 · 有未读更新':'版本动态'} aria-label="版本动态" onClick={()=>go('releases')}>
          <Megaphone/><span>版本动态</span>{unread&&<i className="release-unread" aria-label="有未读更新"/>}
        </button>
        {(settings||canManage)&&<div className="nav-section">管理</div>}
        {settings&&<button data-nav="settings" aria-current={page==='settings'?'page':undefined} title="调度设置" onClick={()=>go('settings')}><SlidersHorizontal/><span>调度设置</span></button>}
        {canManage&&<button data-nav="updates" aria-current={page==='updates'?'page':undefined} title="系统更新" onClick={()=>go('updates')}><ArrowUpCircle/><span>系统更新</span></button>}
      </nav>
      <div className="aside-bottom">
        <div className="server-info" title={init.machine}>
          <Server size={17}/><div><strong>{init.machine}</strong><span className={'connected '+(!connected?'offline':local?'read':'')}><i/>{!connected?'连接中断':local?'本机监测':demo?'体验队列':s.paused?'派发已暂停':'服务已连接'}</span></div>
        </div>
        <div className="profile"><Avatar user={user}/><div title={user}><b className="truncate">{shortName(user)}</b><span>{role}</span></div>
          <button aria-label={dark?'浅色模式':'深色模式'} title={dark?'切换至浅色模式':'切换至深色模式'} className="icon push" onClick={()=>setDark(!dark)}>{dark?<Sun/>:<Moon/>}</button>
        </div>
      </div>
    </aside>
    <div className="workspace">
      <header onMouseDown={drag}>
        <div className="toolbar">
          <button className="icon fold" title={compact?'展开侧栏':'收起侧栏'} onClick={()=>toggle(!compact)} aria-label={compact?'展开侧栏':'收起侧栏'}>{compact?<PanelLeftOpen/>:<PanelLeftClose/>}</button>
          <h1>{titles[page]}</h1>
          <div className="spacer"/>
          {page==='releases'?<div className="window-version">当前版本 <b>{current?'v'+current:'未知'}</b></div>:<>
          <UpdateClock ref={stamp} connected={connected}/>
          <button title="刷新  F5" className="icon refresh" aria-label="刷新" onClick={()=>{spin(true);refresh();clearTimeout(refreshTimer.current);refreshTimer.current=window.setTimeout(()=>spin(false),1800)}}><RefreshCw className={refreshing?'spin':''}/></button>
          {!local&&s.admin&&<button className="btn" data-action="dispatch" title="控制后续派发，不影响已在运行的任务" disabled={!connected||busy} onClick={()=>execute(s.paused?'resume':'pause')}>{s.paused?<Play/>:<Pause/>}{s.paused?'恢复派发':'暂停派发'}</button>}
          {!local&&<button title={full?'请先处理个人队列中已有的实验':'已有公共排位或 GPU 名额时，新实验将进入个人队列'} className="btn primary" data-action="submit" disabled={!connected||full||busy} onClick={()=>submit()}>{full?<><Clock3/>{s.personalQueue?'个人队列已满':'已有候排任务'}</>:<><Plus/>提交实验</>}</button>}
          </>}
        </div>
        <WindowButtons/>
      </header>
      <main><div className="content">
        {failure&&<div className="banner error"><CircleAlert/>{failure} 当前显示上次成功读取的记录。</div>}
        {u&&notice&&showNotice&&<ReleaseBanner notice={notice} u={u} open={()=>go('releases')} dismiss={dismissNotice} restart={restart} disabled={busy||!connected}/>}
        {!local&&s.block&&!showingWait&&<div className="banner warn"><Info/>{s.block}{s.paused?'，已运行的实验不受影响。':''}</div>}
        {ready&&<div className="banner good"><Clock3/><b>轮到你了</b><span className="truncate">{ready.name} · 请在 {new Date(ready.readyUntil!).toLocaleTimeString('zh-CN',{hour12:false})} 前启动</span>
          <button className="link push" onClick={()=>act('adopt',ready)}><Link2/>认领进程</button><button className="link" onClick={()=>act('start',ready)}>确认开始</button></div>}
        {manual&&isQueue&&<div className="banner good"><Activity/>手动计时中，认领进程后可自动释放。
          <button className="link push" onClick={()=>act('adopt',manual)}>认领进程</button><button className="link" onClick={()=>act('finish',manual)}>释放名额</button></div>}
        {(isQueue||page==='monitor'||page==='outside')&&<Device gpu={s.gpu} demo={demo}/>}
        {isQueue&&reserved&&<PausePanel job={reserved} act={act} busy={busy||!connected}/>}
        {isQueue&&!!alerts.length&&<button className="banner warn clickable" onClick={()=>go('outside')}><TriangleAlert/>
          <b>疑似队列外计算</b><span className="truncate">{shortName(alerts[0].user)} · {alerts[0].program} · 60 秒进程均值 {alerts[0].averagePercent}% {alerts.length>1?'等 '+alerts.length+' 个进程':''}</span>
          <span className="push">查看详情</span><ArrowRight/></button>}
        {page==='history'&&!historyReady?<div className="panel empty">正在读取历史记录…</div>:
          (isQueue||page==='history')&&<Jobs key={page} state={s} history={!isQueue} act={act} openGuide={()=>go('agent')}
            openPush={()=>setOverlay({kind:'push'})} openBatch={()=>submit({batch:true})} connected={connected&&!busy}/>}
        {page==='monitor'&&<>
          <div className="banner"><Info/><span>当前为本机只读监测。管理员安装共享服务后，即可提交实验和查看实验室队列。</span>
            <button className="link push" onClick={()=>go('agent')}><Bot/>用 Agent 查 GPU</button></div>
          {hasCompute&&<Outside state={s} claim={()=>{}}/>}
          <Trend/>
          {!hasCompute&&<Outside state={s} claim={()=>{}}/>}
        </>}
        {page==='outside'&&<Outside state={s} claim={p=>submit({process:p,job:s.tasks.find(bindable)})}/>}
        {settings&&<PauseSettings state={s} visible={page==='settings'} connected={connected}/>}
        {page==='updates'&&canManage&&<Updates state={s} connected={connected} restart={restart}/>}
        {page==='releases'&&<Releases current={current} catalog={init.releases??[]} u={u} notice={notice} canRestart={canRestart}
          restart={restart} disabled={busy||!connected} markSeen={markSeen}/>}
        {page==='agent'&&<AgentPage key={s.mode} state={s} notify={notify}><AgentGuide mode={s.mode} path={init.mcpPath} user={user} notify={notify}/></AgentPage>}
        {!demo&&<Performance visible={page==='performance'} gpu={s.gpu} notify={notify}/>}
        {page==='usage'&&(s.usage?<Usage report={s.usage} mode={s.mode} gpuError={!!s.gpu?.error} year={year} chooseYear={setYear} loading={loadedYear!==year}/>:<div className="panel empty">{failure?'暂时无法读取个人用量。':'正在读取个人用量…'}</div>)}
        {page==='queue'&&s.gpu?.counterWarning&&<div className="footnote"><Info/>{s.gpu.counterWarning}</div>}
        {page!=='releases'&&<footer><span><Layers3 size={14}/>{local?'只读模式':demo?'个人体验 · CUDA 已禁用':'共享队列'}</span>
          <span><ChevronsDown size={14}/>{local?'设备信息每 3 秒刷新':'队列每 3 秒刷新'}</span></footer>}
      </div></main>
    </div>
    {overlay?.kind==='submit'&&(overlay.options.batch?<BatchSubmit state={s} cwd={init.cwd} close={close} done={r=>{close();go('queue');notify({text:r.message||'批量实验已提交'})}}/>:
      <Submit state={s} options={overlay.options} saveDraft={saveDraft} restart={upgrade&&connected?restart:undefined} cwd={init.cwd} close={close} done={r=>{close();go('queue');notify({text:r.message||(r.task?.pid?'已认领计算进程':'实验已提交')})}}/>)}
    {overlay?.kind==='push'&&<ExistingGroup demo={demo} close={close} done={()=>{close();notify({text:'推送已创建，可在「Agent 接入 → 推送记录」查看进度'})}}/>}
    {overlay?.kind==='mail'&&<MailDialog state={s} close={close}/>}
    {overlay?.kind==='edit-command'&&<EditCommand job={overlay.job} current={s.tasks.find(j=>j.id===overlay.job.id)} close={close} done={()=>{close();notify({text:'命令已修改，任务状态和排位保持不变'})}}/>}
    {overlay?.kind==='detail'&&<Details job={s.tasks.find(j=>j.id===overlay.job.id)??overlay.job} admin={s.admin} close={close} act={act}/>}
    {overlay?.kind==='confirm'&&<Confirm op={overlay.op} job={overlay.job} close={close} run={()=>execute(overlay.op,overlay.job)} busy={busy}/>}
    {message&&!overlay&&<div className={'toast '+(message.alert?'error':'')} role="status">{message.alert?<CircleAlert/>:<Check/>}{message.text}<button onClick={()=>notify(undefined)} aria-label="关闭通知"><X size={16}/></button></div>}
  </div></FrameState.Provider>
}
createRoot(document.getElementById('root')!).render(<App/>)
