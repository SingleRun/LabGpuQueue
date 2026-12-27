import {useEffect,useRef,useState,type ReactNode,type FormEvent} from 'react'
import {AlertTriangle,Check,ChevronDown,Copy,FolderOpen,Info,Link2,Monitor,RefreshCw,SquareTerminal,X,Plus,Trash2} from 'lucide-react'
import {bindable,editableCommand,inSlot,keyOf,modeLabel,processKind,time,type Job,type ProcessInfo,type Snapshot,type Response} from './model'
import {Actions,JobTime,Status,type Action} from './Jobs'
import {call,refresh} from './bridge'
import {WindowStrip} from './WindowFrame'
import {CommandInput,useCommandHistory} from './CommandInput'
import {PushEditor,PushOption} from './Push'
import {groupIndexes,type PushSpec} from './pushModel'
import {CommandDetails} from './CommandDetails'
import {defaultMail,mailSelection,MailDelivery,MailOptions,MailSettings} from './Mail'

const releaseRule='进程退出，或最近 60 秒的单核 CPU、GPU 和读写均值同时低于 5%、5% 和 100 KB/s 时，自动释放名额，不关闭程序。'

export function Modal({title,children,close,wide=false,locked=false,explicitClose=false}:{title:string;children:ReactNode;close:()=>void;wide?:boolean;locked?:boolean;explicitClose?:boolean}){
  const ref=useRef<HTMLDialogElement>(null)
  useEffect(()=>{const d=ref.current!;d.showModal();return()=>d.close()},[])
  // A text selection released on the backdrop can produce a click targeted at the dialog.
  return <dialog ref={ref} className={wide?'wide':''} aria-label={title}
    onCancel={e=>{e.preventDefault();if(!locked&&!explicitClose)close()}}>
    <div className="modal"><div className="modal-head"><h2>{title}</h2><button type="button" className="icon" aria-label="关闭" disabled={locked} onClick={close}><X size={19}/></button></div>
    {children}</div><WindowStrip/></dialog>
}
type Mode='command'|'manual'|'adopt'
export function MailDialog({state,close,back=false}:{state:Snapshot;close:()=>void;back?:boolean}){
  const [busy,lock]=useState(false)
  return <Modal title="邮件提醒" close={close} locked={busy}>
    <MailSettings state={state} back={close} lock={lock} label={back?'返回提交实验':'完成'}/>
  </Modal>
}
export type SubmitDraft={push?:PushSpec;mode:Mode;name:string;cwd:string;command:string;showTerminal?:boolean;limit:string;mail:typeof defaultMail;choice:string}
export type SubmitOptions={job?:Job;process?:ProcessInfo;draft?:SubmitDraft;batch?:boolean}
export function Submit({state:s,options:o,cwd:initial,close,done,saveDraft,restart}:{state:Snapshot;options:SubmitOptions;cwd:string;close:()=>void;done:(r:Response)=>void;saveDraft:(v:SubmitDraft|null)=>void;restart?:()=>void}){
  const [mode,change]=useState<Mode>(o.draft?.mode??(o.job||o.process?'adopt':'command'))
  const [name,setName]=useState(o.draft?.name??(o.process&&!o.job?o.process.program+' · PID '+o.process.pid:''))
  const [cwd,setCwd]=useState(o.draft?.cwd??initial),[limit,setLimit]=useState(o.draft?.limit??'0')
  const history=useCommandHistory(mode==='command',o.draft?.command??'')
  const {command}=history
  const [showTerminal,setShowTerminal]=useState(o.draft?.showTerminal??true)
  const [error,fail]=useState(''),[busy,setBusy]=useState(false)
  const [mail,updateMail]=useState(o.draft?.mail??defaultMail)
  const [settings,openSettings]=useState(false)
  const [push,setPush]=useState<PushSpec|undefined>(o.draft?.push),[editPush,configure]=useState(false)
  const items=s.candidates||[]
  const [choice,setChoice]=useState(o.draft?.choice??(o.process?keyOf(o.process):items.length===1?keyOf(items[0]):''))
  useEffect(()=>{saveDraft(busy||settings||editPush?null:{mode,name,cwd,command,showTerminal,limit,mail,choice,push})},[busy,settings,editPush,push,mode,name,cwd,command,showTerminal,limit,mail,choice,saveDraft])
  const [refreshing,stamp]=useState(false)
  useEffect(()=>{
    if(!refreshing)return
    const timer=setTimeout(()=>stamp(false),750)
    return ()=>clearTimeout(timer)
  },[refreshing])
  const candidate=items.find(p=>keyOf(p)===choice)
  const target=mode==='adopt'?(o.job||s.tasks.find(bindable)):undefined
  const fixed=!!o.job||!!o.process
  const notify=target?undefined:mailSelection(mail)
  const mailError=notify&&(!s.mail?.bound||!s.mail.enabled)?'邮件提醒不可用，请先绑定邮箱或关闭提醒。':
    notify&&mail.finish&&!mail.success&&!mail.failure&&!mail.timeout&&!mail.cancelled?'请至少选择一种结束事件，或关闭任务结束提醒。':''
  const canSend=!mailError&&!!(target?.name||name.trim())&&(mode!=='command'||(!!command.trim()&&!!cwd.trim()))&&(mode!=='adopt'||!!candidate)
  async function submit(e:FormEvent){
    e.preventDefault()
    if(!canSend||busy)return
    setBusy(true);fail('')
    try {
      const data=target?{id:target.id}:{name:name.trim(),minutes:Number(limit),notify,push}
      const result=mode==='adopt'?await call('adopt',{...data,pid:candidate!.pid,instance:candidate!.instance}):
        await call('submit',{...data,kind:mode,...(mode==='command'?{cwd,command,showTerminal}:{})})
      done(result)
    }catch(e){fail((e as Error).message)}finally{setBusy(false)}
  }
  async function browse(){
    try{const r=await call('browse',{cwd});if(r.message)setCwd(r.message)}catch(e){fail((e as Error).message)}
  }
  if(settings)return <MailDialog state={s} close={()=>openSettings(false)} back/>
  if(editPush)return <PushEditor initial={push} manual={mode!=='command'} demo={s.mode==='demo'} close={()=>configure(false)} ids={['1']}
    options={[{id:'1',name:name||'本次实验',status:'待提交'}]} save={v=>{setPush(v);configure(false)}}/>
  return <Modal title={fixed?'认领计算进程':'提交实验'} close={close} locked={busy} explicitClose>
    <form onSubmit={submit} autoComplete="off" className="submit-form">
      {restart&&<div className="banner"><Info/>新版 v{s.update?.desktop} 已就绪<button type="button" className="link push" disabled={busy} onClick={restart}>保存草稿并重启</button></div>}
      <p className="muted">进入公共队列后，其他人可见实验名和提交者。命令和日志仅本人可见。</p>
      {!fixed&&<div className="segments modes">
        {([['command','自动执行命令',SquareTerminal],['manual','自行启动',Monitor],['adopt','认领已有进程',Link2]] as const).map(([k,t,Icon])=>
          <button key={k} type="button" aria-pressed={mode===k} onClick={()=>{change(k);fail('')}}><Icon size={16}/>{t}</button>)}
      </div>}
      <label className="field">公开实验名<input name="name" value={target?.name??name} readOnly={!!target} onChange={e=>setName(e.target.value)} maxLength={80} autoFocus={!target} placeholder="例如 图像检索 · 基线模型复现" required/></label>
      {mode==='command'?<>
        <label className="field">工作目录<div className="inline"><input name="cwd" maxLength={32000} required value={cwd} onChange={e=>setCwd(e.target.value)}/>
          <button className="btn" type="button" onClick={browse}><FolderOpen/>浏览</button></div></label>
        <CommandInput history={history} busy={busy}/>
        <div className="terminal-choice">
          <label className="mail-option"><input type="checkbox" name="showTerminal" checked={showTerminal} onChange={e=>setShowTerminal(e.target.checked)}/>显示 CMD 输出窗口</label>
          <span>{showTerminal?'关闭窗口不会停止实验。':'后台运行，输出仍保存在个人日志中。'}</span>
        </div>
      </>:mode==='manual'?<div className="instruction">
        <div><b>1</b>轮到时会为你保留 {s.manualGraceMinutes||10} 分钟，届时可在 IDE 或 Notebook 中启动实验。</div>
        <div><b>2</b><span>单进程最近 60 秒 GPU 均值 ≥ {s.gpu?.thresholdPercent||10}% 后可认领。{releaseRule}</span></div>
        <div><b>3</b>找不到进程时可「确认开始」，结束后请主动释放名额。</div>
      </div>:<>
        <label className="field">本账号的 GPU 进程<div className="inline">
          <span className="select"><select value={candidate?choice:''} name="candidate" onChange={e=>setChoice(e.target.value)} required>
            <option value="" disabled>{items.length?'选择实验实际使用的进程':'暂无可认领的 GPU 进程'}</option>
            {items.map(p=><option key={keyOf(p)} value={keyOf(p)}>{p.program}　PID {p.pid}　{processKind(p)}　{p.processAveragePercent!=null?`60 秒均值 ${+p.processAveragePercent.toFixed(2)}%　`:""}会话 {p.sessionId}</option>)}
          </select><ChevronDown size={15}/></span>
          <button type="button" className="btn" onClick={()=>{refresh();stamp(true)}}><RefreshCw className={refreshing?'spin':''}/>刷新</button></div></label>
        <div className="helper"><Info/>{s.mode==='demo'?'体验队列不连接真实显卡，认领进程需要共享服务。':
          '单进程须采满 60 秒，GPU 均值 ≥ '+(s.gpu?.thresholdPercent||10)+'%。'+(target&&inSlot(target)?'认领后归入当前实验。':'轮到你时开始检测。')+releaseRule}</div>
      </>}
      {!target&&<label className="limit">最长运行时间<input type="number" name="minutes" min="0" step="1" max={s.maxMinutes||525600} value={limit} onChange={e=>setLimit(e.target.value)}/>分钟
        <span>填 0 {s.maxMinutes?'使用管理员上限 '+s.maxMinutes+' 分钟':mode==='manual'?'未绑定默认 60 分钟，认领后按空闲释放':mode==='adopt'?'不设时限，仍按空闲释放':'不设上限'}</span></label>}
      {target?<MailDelivery job={target}/>:<MailOptions mail={s.mail} manual={mode!=='command'} value={mail} change={v=>{updateMail(v);fail('')}} settings={()=>openSettings(true)}/>}
      {!target&&s.pushCounts&&<PushOption value={push} edit={()=>configure(true)} clear={()=>setPush(undefined)}/>}
      {(mailError||error)&&<div role="alert" className="form-error">{mailError||error}</div>}
      <div className="modal-actions">
        <button type="submit" className="btn primary" disabled={busy||!canSend}>{busy?'提交中…':mode==='adopt'?'确认认领':'提交排队'}</button></div>
    </form>
  </Modal>
}

type BatchDraft={push?:PushSpec;key:number;name:string;mode:'command'|'manual';cwd:string;command:string;limit:string;showTerminal:boolean;mail:typeof defaultMail}
function batchRow(key:number,cwd:string):BatchDraft{
  return {key,name:'',mode:'command',cwd,command:'',limit:'0',showTerminal:true,mail:defaultMail}
}
function batchIssue(x:BatchDraft,s:Snapshot){
  if(!x.name.trim())return '请填写实验名'
  if(x.mode==='command'&&(!x.cwd.trim()||!x.command.trim()))return '请填写工作目录和实验命令'
  if(!/^\d+$/.test(x.limit)||+x.limit>(s.maxMinutes||525600))return '请填写有效的运行时限'
  if(mailSelection(x.mail)&&(!s.mail?.bound||!s.mail.enabled))return '请先绑定邮箱或关闭提醒'
  if(x.mail.finish&&!x.mail.success&&!x.mail.failure&&!x.mail.timeout&&!x.mail.cancelled)return '请选择至少一种结束事件'
  return ''
}
function BatchCommand({row,busy,update}:{row:BatchDraft;busy:boolean;update:(x:Partial<BatchDraft>)=>void}){
  const history=useCommandHistory(true,row.command,command=>update({command}))
  return <CommandInput history={history} busy={busy}/>
}
export function BatchSubmit({state:s,cwd:initial,close,done}:{state:Snapshot;cwd:string;close:()=>void;done:(r:Response)=>void}){
  const [rows,setRows]=useState<BatchDraft[]>(()=>[batchRow(0,initial)])
  const [selected,setSelected]=useState(0),[busy,setBusy]=useState(false),[error,fail]=useState('')
  const [settings,openSettings]=useState(false)
  const nextKey=useRef(1),list=useRef<HTMLDivElement>(null)
  const current=rows[selected]
  const [editPush,configure]=useState<'item'|'group'>()
  const [group,setGroup]=useState<{spec:PushSpec;ids:string[]}>()
  const indexes=group?groupIndexes(rows,group.ids):[]
  const inGroup=indexes.includes(selected+1)
  const available=Math.min(50,s.personalQueue?.available??0)
  const invalid=rows.findIndex(x=>!!batchIssue(x,s))
  const issue=group&&!indexes.length?'请重新选择推送组成员或关闭分组推送。':rows.length>available?'当前还能提交 '+available+' 项，请减少批次或先处理已有实验。':
    invalid>=0?'第 '+(invalid+1)+' 项'+batchIssue(rows[invalid],s):''
  useEffect(()=>{
    const el=list.current?.children[selected]
    if(el&&list.current){
      const box=el.getBoundingClientRect(),parent=list.current.getBoundingClientRect()
      if(box.top<parent.top||box.bottom>parent.bottom)list.current.scrollTop+=box.top-parent.top
    }
  },[selected,settings])
  function update(patch:Partial<BatchDraft>){
    fail('')
    setRows(v=>v.map(x=>x.key===current.key?{...x,...patch}:x))
  }
  function add(){
    const item=batchRow(nextKey.current++,current.cwd||initial)
    setRows(v=>[...v,item]);setSelected(rows.length);fail('')
  }
  function remove(i:number){
    if(group)setGroup({...group,ids:group.ids.filter(id=>id!==String(rows[i].key))})
    setRows(v=>v.filter((_,n)=>n!==i))
    setSelected(i<selected?selected-1:Math.min(selected,rows.length-2));fail('')
  }
  async function browse(){
    try{const r=await call('browse',{cwd:current.cwd});if(r.message)update({cwd:r.message})}
    catch(e){fail((e as Error).message)}
  }
  async function submit(e:FormEvent){
    e.preventDefault();if(issue||busy)return
    setBusy(true);fail('')
    try{
      const items=rows.map(x=>({kind:x.mode,name:x.name.trim(),minutes:Number(x.limit),notify:mailSelection(x.mail),push:x.push,
        ...(x.mode==='command'?{cwd:x.cwd,command:x.command,showTerminal:x.showTerminal}:{})}))
      done(await call('submit-batch',{items,push:group?{...group.spec,indexes}:undefined}))
    }catch(e){fail((e as Error).message);setBusy(false)}
  }
  if(settings)return <MailDialog state={s} close={()=>openSettings(false)} back/>
  if(editPush){
    const together=editPush==='group'
    const options=rows.map((x,i)=>({id:String(x.key),name:x.name||'第 '+(i+1)+' 项',status:'待提交'}))
    return <PushEditor demo={s.mode==='demo'} manual={!together&&current.mode==='manual'} choose={together} options={options}
      ids={together?(group?.ids??options.map(x=>x.id)):[String(current.key)]} initial={together?group?.spec:current.push}
      close={()=>configure(undefined)} save={(spec,ids)=>{
        if(together){
          setGroup({spec,ids})
          setRows(v=>v.map(x=>ids.includes(String(x.key))?{...x,push:undefined}:x))
        }else update({push:spec})
        configure(undefined)
      }}/>
  }
  return <Modal title="批量提交实验" close={close} locked={busy} explicitClose>
    <form onSubmit={submit} autoComplete="off" className="submit-form wide-batch">
      <p className="muted">按列表顺序提交。每人最多占一个公共排位或 GPU 名额，其余实验在个人队列中等待。</p>
      <fieldset className="batch-body" disabled={busy}>
        <div className="batch-nav">
          <div className="batch-heading">本次实验 <span>{rows.length} / {available}</span></div>
          <div className="batch-list" ref={list}>{rows.map((x,i)=><div className={'batch-line '+(i===selected?'chosen':'')} key={x.key}>
            <button type="button" aria-pressed={i===selected} onClick={()=>setSelected(i)}>
              <span className="batch-num">{i+1}</span>
              <span className="truncate" title={x.name}>{x.name.trim()||'未命名实验'}<small>{x.mode==='manual'?'自行启动':'命令执行'}{batchIssue(x,s)?' · 待填写':''}{indexes.includes(i+1)?' · 整组推送':x.push?' · 单项推送':''}</small></span>
            </button>
            <button type="button" className="icon tiny" aria-label={'删除第 '+(i+1)+' 项'} disabled={rows.length===1} onClick={()=>remove(i)}><Trash2/></button>
          </div>)}</div>
          <button type="button" className="link add-experiment" disabled={rows.length>=available} onClick={add}><Plus/>添加实验</button>
        </div>
        <div className="batch-edit" key={current.key}>
          <div className="segments modes">{([['command','自动执行命令',SquareTerminal],['manual','自行启动',Monitor]] as const).map(([mode,title,Icon])=>
            <button type="button" key={mode} aria-pressed={current.mode===mode} onClick={()=>update({mode})}><Icon size={16}/>{title}</button>)}</div>
          <label className="field">实验名<input name="name" value={current.name} onChange={e=>update({name:e.target.value})} maxLength={80} placeholder="进入公共队列后对所有用户可见" required autoFocus/></label>
          {current.mode==='command'?<>
            <label className="field">工作目录<div className="inline"><input name="cwd" maxLength={32000} value={current.cwd} onChange={e=>update({cwd:e.target.value})} required/>
              <button className="btn" type="button" onClick={browse}><FolderOpen/>浏览</button></div></label>
            <BatchCommand row={current} update={update} busy={busy}/>
            <div className="terminal-choice"><label className="mail-option"><input type="checkbox" name="showTerminal" checked={current.showTerminal} onChange={e=>update({showTerminal:e.target.checked})}/>显示 CMD 输出窗口</label>
              <span>输出仍会保存在个人日志中。</span></div>
          </>:<p className="helper">轮到你后，请在 {s.manualGraceMinutes||10} 分钟内确认开始或认领进程。</p>}
          <label className="limit">最长运行时间<input name="minutes" type="number" min="0" step="1" max={s.maxMinutes||525600} required value={current.limit} onChange={e=>update({limit:e.target.value})}/>分钟
            <span>填 0 {s.maxMinutes?'采用管理员上限':current.mode==='manual'?'未绑定时默认 60 分钟':'不设上限'}</span></label>
          <MailOptions mail={s.mail} manual={current.mode==='manual'} value={current.mail} change={mail=>update({mail})} settings={()=>openSettings(true)}/>
          {s.pushCounts&&(inGroup?<p className="muted">此项已加入整组推送，不再单独发送。</p>:
            <PushOption value={current.push} label="单独推送此项到 Codex" edit={()=>configure('item')} clear={()=>update({push:undefined})}/>)}
        </div>
      </fieldset>
      {s.pushCounts&&<PushOption label="整组有结果后推送到 Codex" value={group?.spec} summary={'已选 '+indexes.length+' / '+rows.length+' 项'}
        edit={()=>configure('group')} clear={()=>setGroup(undefined)}/>}
      {!group&&rows.some(x=>x.push)&&<p className="muted">保存整组推送时，选中的实验将取消单独推送。</p>}
      <div className="modal-actions">
        {error?<span role="alert" className="form-error">{error}</span>:
          <span className="muted">{issue||'全部通过检查后才会一起入队。'}</span>}
        <button type="submit" className="btn primary" disabled={busy||!!issue}>{busy?'提交中…':'批量提交 '+rows.length+' 项'}</button>
      </div>
    </form>
  </Modal>
}

export function EditCommand({job,current,close,done}:{job:Job;current?:Job;close:()=>void;done:()=>void}){
  const [original,setOriginal]=useState<{cwd:string;line:string;revision:number}>()
  const [line,setLine]=useState('')
  const [error,fail]=useState('')
  const [busy,lock]=useState(false)
  const [attempt,reload]=useState(0)
  const canEdit=!!current&&editableCommand(current)
  useEffect(()=>{
    let live=true
    call('read-command',{id:job.id}).then(r=>{
      if(!live)return
      if(!r.commandLine||!r.cwd||r.revision==null)throw new Error('请完整更新调度服务后再修改命令。')
      setOriginal({cwd:r.cwd,line:r.commandLine,revision:r.revision})
      setLine(r.commandLine)
    }).catch(e=>{if(live)fail(e.message)})
    return ()=>{live=false}
  },[job.id,attempt])
  const enabled=canEdit&&!!original&&!!line.trim()&&line!==original.line&&!busy
  async function save(e:FormEvent){
    e.preventDefault()
    if(!enabled||!original)return
    lock(true);fail('')
    try{
      await call('edit-command',{id:job.id,revision:original.revision,command:line})
      done()
    }catch(e){fail((e as Error).message);lock(false);refresh()}
  }
  return <Modal title="修改命令" close={close} locked={busy} explicitClose>
    <form onSubmit={save} autoComplete="off" className="submit-form">
      <div className="detail-heading"><strong>{job.name}</strong>{current&&<Status job={current}/>}</div>
      {original?<><label className="field">工作目录<input readOnly value={original.cwd} title={original.cwd}/></label>
        <label className="field">实验命令<textarea name="editCommand" className="mono" value={line}
          autoFocus required spellCheck={false} readOnly={!canEdit||busy} onChange={e=>{setLine(e.target.value);fail('')}}/></label>
        <div className="helper"><Info/>{current?.status==='paused'?'编辑期间倒计时继续。超时后仍可保存命令，解冻后重新排队。':current?.status==='held'?'保存后保持冻结。解冻后按个人顺序补入公共队尾。':current?.pauseOnTurn?'保存后仍保留排位，轮到时开始倒计时，不会自动执行。':'保存后保留原排位和其他设置。编辑期间仍会正常派发，请在实验开始前保存。'}</div>
      </>:!error&&canEdit&&<p className="muted">正在读取你的实验命令…</p>}
      {(!canEdit||error)&&<div role="alert" className="form-error">{!canEdit?'实验状态已变化，无法再修改命令。':error}</div>}
      <div className="modal-actions">
        {error&&canEdit&&<button type="button" className="link" onClick={()=>{setOriginal(undefined);fail('');reload(x=>x+1)}}>重新加载原命令</button>}
        <button type="button" className="btn" disabled={busy} onClick={close}>取消</button>
        <button type="submit" className="btn primary" disabled={!enabled}>{busy?'保存中…':'保存修改'}</button>
      </div>
    </form>
  </Modal>
}

export function Details({job:j,admin,act,close}:{job:Job;admin:boolean;act:Action;close:()=>void}){
  const [log,setLog]=useState('正在读取…')
  const [copied,setCopied]=useState(false)
  const viewer=useRef<HTMLPreElement>(null)
  const readable=j.kind==='command'&&j.mine
  useEffect(()=>{
    if(!readable)return
    let disposed=false, timer=0, polling=false
    async function poll(){
      clearTimeout(timer)
      if(polling||disposed||document.hidden)return
      polling=true
      try{
        const r=await call('logs',{id:j.id})
        if(!disposed)setLog(r.log||'暂无日志。')
      }catch(e){if(!disposed)setLog((e as Error).message)}
      polling=false
      if(!disposed&&!document.hidden&&(j.status==='running'||j.commandRunning))timer=window.setTimeout(poll,2500)
    }
    document.addEventListener('visibilitychange',poll)
    poll()
    return ()=>{disposed=true;clearTimeout(timer);document.removeEventListener('visibilitychange',poll)}
  },[j.id,j.status,j.commandRunning,readable])
  const follow=useRef(true)
  useEffect(()=>{const el=viewer.current;if(el&&follow.current)el.scrollTop=el.scrollHeight},[log])
  useEffect(()=>{
    const el=viewer.current
    if(!el)return
    // A change in the available log height must not hide the latest output.
    const observer=new ResizeObserver(()=>{if(follow.current)el.scrollTop=el.scrollHeight})
    observer.observe(el)
    return ()=>observer.disconnect()
  },[readable])
  return <Modal title="实验详情" wide close={close}>
    <div className="detail-body">
      <div className="detail-heading"><strong>{j.name}</strong><Status job={j}/></div>
      <div className="details-grid">
        <span>提交者<b>{j.user}</b></span><span>启动方式<b>{modeLabel(j)} {j.pid&&' · PID '+j.pid}</b></span>
        <span>任务编号<button onClick={()=>{act('copy',j);setCopied(true)}}>{j.id}{copied?<Check/>:<Copy/>}</button></span>
        <span>提交时间<b>{time(j.submittedAt,true)}</b></span>
        <span>{j.status==='paused'?'名额保留至':j.status==='ready'?'请在此时间前启动':'开始时间'}<b>{time(j.pauseUntil||j.readyUntil||j.startedAt,true)}</b></span>
        <span>运行时长<b><JobTime job={j}/>{j.exitCode!=null?' · 退出码 '+j.exitCode:''}</b></span>
      </div>
      {j.claimActivity&&<div className="instruction" data-claim-activity>
        <strong>{!j.claimActivity.available?'等待进程计数器，暂不判断空闲':j.claimActivity.observedSeconds<60?
          '空闲检测 · 已采样 '+j.claimActivity.observedSeconds+' / 60 秒':'最近 60 秒进程均值'}</strong>
        {j.claimActivity.observedSeconds===60&&<section className="details-grid">
          <span>单核 CPU<b>{j.claimActivity.cpuPercent}%</b></span>
          <span>GPU<b>{j.claimActivity.gpuPercent}%</b></span>
          <span>读写合计<b>{j.claimActivity.ioKBps} KB/s</b></span>
        </section>}
        <p className="muted">{releaseRule}</p>
      </div>}
      {j.kind==='command'&&inSlot(j)&&<p className="muted">最长运行时间　{j.timeLimitMinutes?j.timeLimitMinutes+' 分钟':'0 分钟（无上限）'}</p>}
      {j.reason&&<p className="muted">{j.reason}</p>}
      <MailDelivery job={j}/>
      {readable&&(j.commandRevision!=null||editableCommand(j))&&<CommandDetails key={j.id+'/'+j.commandRevision} id={j.id}/>}
      {!readable&&<div className="instruction">{j.kind==='command'?'命令和日志仅提交者可见。':j.status==='ready'?'请从自己的应用启动实验，再认领计算进程或确认开始。':j.status==='running'?'实验输出保留在原程序。释放名额不会停止该进程。':'自行启动的实验由原程序保存输出。'}</div>}
    </div>
    {readable&&<><div className="log-title"><SquareTerminal size={16}/>个人日志<span>{j.showTerminal===false?'后台运行 · ':''}最近 300 行</span></div>
      <pre ref={viewer} onScroll={e=>{const p=e.currentTarget;follow.current=p.scrollHeight-p.clientHeight-p.scrollTop<20}}>{log}</pre></>}
    <div className="detail-actions"><Actions job={j} admin={admin} act={act}/><button className="btn push" onClick={close}>关闭</button></div>
  </Modal>
}

export function Confirm({op,job:j,close,run,busy}:{op:string;job:Job;close:()=>void;run:()=>void;busy:boolean}){
  const stopping=op==='pause-task'
  const freezing=op==='freeze'
  const name=freezing?'停止命令并冻结':stopping?'暂停任务':op==='start'?'确认开始':op==='finish'?'释放名额':'取消任务'
  const note=freezing?'原命令仍在运行。冻结会立即终止命令及其子进程，未保存的进度可能丢失。任务将释放 GPU 并移到个人队尾冻结，保留命令和已有日志。':stopping?'将停止当前命令及其子进程，未保存的训练进度可能丢失。保留命令和日志，继续时将重新执行。每轮保留 GPU '+j.pauseMinutes+' 分钟，最后 '+j.renewWindowMinutes+' 分钟可续钟。再次暂停沿用剩余时间。':
    op==='start'?'请确认你已自行启动实验。未绑定进程时请主动释放名额，本次最长保留 '+(j.timeLimitMinutes||60)+' 分钟。':
    op==='finish'?'释放后队列将继续派发。自行启动的程序会继续运行。':
    j.kind==='manual'?'仅取消登记，自行启动的计算进程会继续运行。':j.status==='running'||j.commandRunning?'这会终止正在运行的实验及其子进程。':'该任务将从候排列表中移除。'
  return <Modal title={name} close={close} locked={busy}><div className="confirm"><AlertTriangle size={20}/><div><b>{j.name}</b><p>{note}</p></div></div>
    <div className="modal-actions"><button className="btn" disabled={busy} onClick={close} autoFocus>返回</button><button disabled={busy} className={'btn '+(op==='cancel'||stopping||freezing?'danger':'primary')} onClick={run}>{stopping?'停止执行并暂停':name}</button></div>
  </Modal>
}
