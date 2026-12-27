import {useEffect,useState,useRef,type ReactNode} from 'react'
import {Bot,Check,ChevronRight,Clock3,RefreshCw,Send,Star,Plus,Search,Inbox,MessageSquareText} from 'lucide-react'
import {Modal} from './Dialogs'
import {call,refresh} from './bridge'
import {active,statusName,time,type Snapshot,type Response} from './model'
import {deliveryNames,eventNames,keys,outcomes,prepareSpec,retryable,templates,templateTab,uuid,
  type EventKey,type PushSpec,type Rule,type AgentTarget,type Member} from './pushModel'

type Notice=(message:{text:string;alert?:boolean})=>void
type Prompt={title:string;text:string;label:string;run:()=>Promise<void>}
function ConfirmPush({prompt,close}:{prompt:Prompt;close:()=>void}){
  const [busy,setBusy]=useState(false),[error,fail]=useState('')
  async function accept(){
    setBusy(true)
    try{await prompt.run();close()}catch(e){fail((e as Error).message);setBusy(false)}
  }
  return <Modal title={prompt.title} close={close} locked={busy}>
    <p className="push-copy">{prompt.text}</p>
    {error&&<p className="form-error" role="alert">{error}</p>}
    <div className="modal-actions"><button className="btn" disabled={busy} onClick={close}>返回</button>
      <button className="btn primary" disabled={busy} onClick={accept}>{prompt.label}</button></div>
  </Modal>
}

function Targets({chosen,pick,onDefault,test}:{chosen?:string;pick?:(t:AgentTarget)=>void;onDefault?:(t:AgentTarget)=>void;test?:(t:AgentTarget)=>void}){
  const [items,set]=useState<AgentTarget[]>([]),[error,fail]=useState(''),[busy,lock]=useState(false)
  const [query,search]=useState(''),[saved,toggle]=useState(false),[cursor,more]=useState<string>()
  const version=useRef(0)
  async function load(book=false,term='',page?:string){
    const seq=++version.current
    lock(true);fail('');toggle(book)
    if(!page){set([]);more(undefined)}
    const q=term.trim()
    try{
      const response=await call('agent-targets',book?{savedOnly:true}:uuid(q)?{target:q}:{search:q,cursor:page})
      if(seq!==version.current)return
      const list=response.targets||[]
      if(!page&&!q){
        const preferred=list.find(t=>t.isDefault)
        if(preferred)onDefault?.(preferred)
      }
      set(previous=>page?[...previous,...list.filter(t=>!previous.some(x=>x.id===t.id))]:list)
      more(response.cursor)
    }catch(e){if(seq===version.current)fail((e as Error).message)}
    finally{if(seq===version.current)lock(false)}
  }
  useEffect(()=>{
    void load()
    if(onDefault&&!chosen)call('agent-targets',{savedOnly:true}).then(r=>{
      const t=r.targets?.find(x=>x.isDefault)
      if(t)onDefault(t)
    }).catch(()=>{})
    return ()=>{version.current++}
  },[])
  async function bookmark(t:AgentTarget,favorite:boolean,isDefault:boolean){
    lock(true);fail('')
    try{
      const book=(await call('agent-bookmark',{target:t.id,favorite,isDefault})).targets||[]
      set(prev=>saved?book:prev.map(item=>({...item,favorite:false,isDefault:false,...book.find(x=>x.id===item.id)})))
    }catch(e){fail((e as Error).message)}finally{lock(false)}
  }
  return <div className="push-targets">
    <div className="push-bar">
      <label className="push-search"><Search size={15}/><input aria-label="搜索会话" value={query} placeholder="搜索会话名称或粘贴 UUID" maxLength={128}
        onKeyDown={e=>{if(e.key==='Enter'&&!e.nativeEvent.isComposing){e.preventDefault();void load(false,query)}}}
        onChange={e=>search(e.target.value)}/></label>
      <button className="btn" disabled={busy} onClick={()=>load(false,query)}>搜索</button>
      <button className="icon" aria-label="刷新会话" title="刷新会话" onClick={()=>{search('');void load(saved)}} disabled={busy}><RefreshCw className={busy?'spin':''}/></button>
    </div>
    <div className="push-bar push-switch">{['本机最近','已绑定'].map((label,i)=><button key={label} className="link" aria-pressed={saved===!!i}
      onClick={()=>{search('');void load(!!i)}}>{label}</button>)}</div>
    {error&&<p role="alert" className="form-error">{error}</p>}
    <div className="push-list">{items.map(t=><div className={'push-target'+(t.id===chosen?' selected':'')} key={t.id}>
      {pick?<button className="push-name" onClick={()=>pick(t)} aria-pressed={chosen===t.id} title={t.id+'\n'+(t.cwd||'')}>
        <span className="truncate">{t.title}</span><small className="truncate">{t.isDefault?'默认 · ':''}{t.cwd||t.id}</small></button>:
        <div className="push-name"><strong className="truncate" title={t.title}>{t.title}</strong>
          <small className="truncate" title={t.cwd}>{t.cwd||'无项目'}{t.updatedAt?' · '+time(new Date(t.updatedAt*1000).toISOString()):''}</small>
          <small className="mono">{t.id}</small></div>}
      {pick?(t.id===chosen?<Check size={16}/>:<ChevronRight size={15}/>):<>
        <button className="icon" disabled={busy} title={t.favorite?'取消收藏':'收藏'} aria-label={t.favorite?'取消收藏':'收藏'} onClick={()=>bookmark(t,!t.favorite,t.isDefault)}><Star fill={t.favorite?'var(--amber)':'none'}/></button>
        <button className="btn" disabled={busy} aria-pressed={t.isDefault} onClick={()=>bookmark(t,t.favorite,!t.isDefault)}>{t.isDefault?'取消默认':'设为默认'}</button>
        <button className="btn" disabled={busy} onClick={()=>test?.(t)}><Send/>测试</button></>}
    </div>)}
    {!items.length&&!error&&<p className="muted">{busy?'正在读取会话…':saved?'还没有绑定会话。收藏或设为默认后会显示在这里。':'未找到会话。请确认 Codex 已登录，或输入完整会话 UUID。'}</p>}
    {cursor&&<button className="link" disabled={busy} onClick={()=>load(false,query,cursor)}>加载更多</button>}</div>
  </div>
}

type Save=(push:PushSpec,ids:string[],confirmed:boolean)=>void|Promise<void>
export function PushEditor({initial,options,ids,choose=false,save,close,demo,manual=false,label='保存设置'}:{
  initial?:PushSpec;options:Member[];ids:string[];choose?:boolean;save:Save;close:()=>void;demo:boolean;manual?:boolean;label?:string
}){
  const [spec,change]=useState<PushSpec>(initial??{target:'',wake:true})
  const [enabled,toggle]=useState<EventKey[]>(()=>initial?keys.filter(k=>!!initial[k]):manual?['released']:['success','failure'])
  const [selected,select]=useState(ids),[filter,search]=useState(''),[busy,lock]=useState(false)
  const [error,fail]=useState(''),[immediate,confirm]=useState(false),[targetName,name]=useState('')
  const [preview,show]=useState(false)
  const members=options.filter(x=>selected.includes(x.id))
  const checked=prepareSpec(spec,enabled,members.length)
  const available=options.filter(x=>(x.name+x.id).toLowerCase().includes(filter.toLowerCase()))
  function update(patch:Partial<PushSpec>){change(s=>({...s,...patch}));fail('');confirm(false)}
  function useDefault(t:AgentTarget){change(s=>s.target?s:{...s,target:t.id});if(!initial)name(old=>old||t.title)}
  async function commit(){
    if(!checked.value||busy)return
    lock(true);fail('')
    try{await save(checked.value,selected,immediate)}
    catch(e){
      if((e as {code?:string}).code==='confirm_immediate')confirm(true)
      fail((e as Error).message);lock(false)
    }
  }
  return <Modal title={choose?'实验组推送':'实验结果推送'} close={close} locked={busy} explicitClose>
    <div className="push-editor">
      <div className="push-columns">
        <section>
          <div className="push-route-head"><h3>目标会话</h3>
            {spec.target&&<div className="push-chosen" title={spec.target}><Check size={15}/><span className="truncate">{targetName||spec.target}</span></div>}
            <label className="mail-option push-wake"><input type="checkbox" checked={spec.wake} onChange={e=>update({wake:e.target.checked})}/>自动唤醒会话</label>
          </div>
          <p className="muted">{demo?'体验模式仅模拟推送。':spec.wake?'忙时排队。自动处理会消耗 Codex 额度，并沿用会话权限。':'仅排入会话，等待你打开或会话自行读取。'}</p>
          <Targets chosen={spec.target} pick={t=>{update({target:t.id});name(t.title)}} onDefault={useDefault}/>
          {choose&&<><div className="push-bar"><h3>选择本人实验</h3><small>{selected.length} / 50</small>
            <button className="link push" onClick={()=>{select(selected.length?[]:available.slice(0,50).map(m=>m.id));confirm(false);fail('')}}>{selected.length?'清空':'全选'}</button></div>
            {options.length>6&&<input className="member-filter" placeholder="搜索名称或任务编号" aria-label="搜索实验" value={filter} onChange={e=>search(e.target.value)}/>}
            <div className="push-members">{available.map(m=><label key={m.id} className="mail-option" title={m.name+' · '+m.id}>
              <input type="checkbox" checked={selected.includes(m.id)} disabled={selected.length>=50&&!selected.includes(m.id)}
                onChange={e=>{select(e.target.checked?[...selected,m.id]:selected.filter(id=>id!==m.id));confirm(false);fail('')}}/>
              <span className="truncate">{m.name}</span><small>{statusName[m.status]||m.status}</small></label>)}
              {!available.length&&<p className="muted">没有可选的实验</p>}</div>
            <label className="field">推送组名<input placeholder="可选，默认按实验数量命名" maxLength={80} value={spec.title||''} onChange={e=>update({title:e.target.value})}/></label>
          </>}
          {choose&&options.some(m=>m.status==='待提交')&&<p className="muted">保存后，所选实验只发整组通知。未选项仍保留单独设置。</p>}
        </section>
        <section>
          <div className="push-bar"><h3>{members.length>1?'全部实验有结果后汇总':'按实验结果发送'}</h3>
            <button className="link push" onClick={()=>show(!preview)}><MessageSquareText size={15}/>{preview?'返回编辑':'消息预览'}</button></div>
          {preview?<div className="preview-box">
            <p className="muted">实际发送时会附上推送编号、实验状态、时长和已有退出码。不会自动附带命令或日志。</p>
            {keys.filter(k=>enabled.includes(k)&&(k!=='alert'||members.length>1)).map(k=><div key={k}><b>{eventNames[k]}</b><p>{spec[k]||'尚未填写'}</p></div>)}
            <b>实验清单 · {members.length} 项</b>{members.map(m=><p key={m.id}>{m.name} · {statusName[m.status]||m.status}</p>)}
          </div>:<>
          <p className="muted">在空白消息框按 <kbd>Tab</kbd> 填入范本，再按需要修改。</p>
          {keys.filter(k=>k!=='alert'||members.length>1).map(k=><div key={k} className="push-event">
            <label className="mail-option"><input type="checkbox" checked={enabled.includes(k)} onChange={e=>{
              toggle(e.target.checked?[...enabled,k]:enabled.filter(x=>x!==k));confirm(false);fail('')
            }}/>{eventNames[k]}{enabled.includes(k)&&<small>{spec[k]?.length||0} / 2000</small>}</label>
            {enabled.includes(k)&&<textarea name={'push-'+k} aria-label={eventNames[k]+'消息'} value={spec[k]||''} maxLength={2000} placeholder={templates[k]}
              onChange={e=>update({[k]:e.target.value})} onKeyDown={e=>{
                if(!templateTab(e.key,e.shiftKey,e.nativeEvent.isComposing,e.currentTarget.value)||e.ctrlKey||e.metaKey||e.altKey)return
                e.preventDefault()
                if(!document.execCommand('insertText',false,templates[k]))update({[k]:templates[k]})
              }}/>}
          </div>)}
          <p className="muted">{members.length>1?'按失败、超时、取消、释放、成功的顺序判定。未单设超时消息时，整组超时用失败消息。超时仍在运行时继续等待。':'超时可能仍在运行。手动或自动释放只说明已让出名额。'}</p>
          </>}
        </section>
      </div>
      <div className="modal-actions"><span className={error?'form-error':'muted'} role="status">{error||checked.error||(spec.wake?'将自动唤醒所选会话，忙时按顺序投递。':'消息仅排入所选会话。')}</span>
        <button className="btn push" disabled={busy} onClick={close}>返回</button><button type="button" className="btn primary" data-action="save-push" disabled={busy||!checked.value} onClick={commit}>{immediate?'确认立即发送':label}</button></div>
    </div>
  </Modal>
}

export function PushOption({value,edit,clear,label='推送到 Codex 会话',summary}:{value?:PushSpec;edit:()=>void;clear:()=>void;label?:string;summary?:string}){
  return <div className="push-option">
    <label className="mail-option"><input type="checkbox" checked={!!value} onChange={e=>e.target.checked?edit():clear()}/><Bot size={16}/>{label}</label>
    {value&&<span className="truncate">{summary||keys.filter(k=>value[k]).map(k=>eventNames[k]).join('、')}</span>}
    <button className="link push" type="button" onClick={edit}>{value?'编辑':'设置'}</button>
  </div>
}

export function ExistingGroup({rule,close,demo,done}:{rule?:Rule;close:()=>void;demo:boolean;done:()=>void}){
  const [options,set]=useState<Member[]>(),[error,fail]=useState('')
  useEffect(()=>{
    let live=true
    call('push-jobs').then(r=>{
      if(!live)return
      const rows=(r.tasks||[]).filter(j=>j.mine).sort((a,b)=>Number(active(b))-Number(active(a))||b.submittedAt.localeCompare(a.submittedAt))
      set([...rows,...(rule?.members||[]).filter(m=>!rows.some(j=>j.id===m.id))])
    }).catch(e=>{if(live)fail(e.message)})
    return ()=>{live=false}
  },[rule])
  if(!options)return <Modal title="实验组推送" close={close}><p className="push-copy">{error||'正在读取本人实验…'}</p></Modal>
  return <PushEditor demo={demo} options={options} choose initial={rule?.push} ids={rule?.members.map(m=>m.id)||[]} close={close}
    label={rule?.closedAt?'重新启用':rule?'保存修改':'创建推送'} save={async(push,taskIds,confirmImmediate)=>{
      await call(rule?'push-update':'push-create',{id:rule?.id,revision:rule?.revision,rearm:!!rule?.closedAt,push,taskIds,confirmImmediate})
      done()
    }}/>
}

export function AgentPage({state:s,children,notify}:{state:Snapshot;children:ReactNode;notify:Notice}){
  const [tab,choose]=useState(0),[prompt,ask]=useState<Prompt>()
  const counts=s.pushCounts
  if(s.mode==='readonly'||!counts)return <>{children}</>
  return <>
    <div className="push-bar agent-tabs">
      <div className="segments">{['MCP 指南','会话管理','推送记录'].map((t,i)=><button key={t} data-agent-tab={i} aria-pressed={tab===i} onClick={()=>choose(i)}>{t}</button>)}</div>
      {s.mode==='demo'?<small>体验模式 · 仅模拟推送</small>:<small>仅本人可见</small>}
    </div>
    {!tab?children:tab===1?<section className="panel agent-sessions">
      <h2>Codex 桌面会话</h2><p className="muted">收藏常用会话，或为新推送设置默认目标。更改默认会话不会改动已保存的推送。已绑定列表保存在本机，投递前会再次核对账号。</p>
      <Targets test={t=>ask({title:'测试会话连接',text:'向「'+t.title+'」发送一条测试消息并唤醒会话。'+(s.mode==='demo'?'当前仅模拟。':'会消耗少量 Codex 额度。')+'\n'+t.id,label:'确认测试',run:async()=>{
        await call('push-test',{target:t.id});choose(2);notify({text:'测试消息已加入推送队列'})
      }})}/>
    </section>:<Records state={s} notify={notify} ask={ask}/>}
    {prompt&&<ConfirmPush prompt={prompt} close={()=>ask(undefined)}/>}
  </>
}

function Records({state:s,notify,ask}:{state:Snapshot;notify:Notice;ask:(p:Prompt)=>void}){
  const [page,set]=useState<Response>(),[pages,go]=useState([0]),[reload,bump]=useState(0)
  const [edit,open]=useState<{rule?:Rule}>(),[preview,show]=useState(''),[error,fail]=useState('')
  const [saved,book]=useState<AgentTarget[]>([])
  const offset=pages[pages.length-1],counts=page?.pushCounts||s.pushCounts!
  useEffect(()=>{call('agent-targets',{savedOnly:true}).then(r=>book(r.targets||[])).catch(()=>{})},[])
  useEffect(()=>{
    let live=true,timer:number
    async function read(){
      try{
        if(!document.hidden){
          const r=await call('push-list',{offset})
          if(live){set(r);fail('')}
        }
      }catch(e){if(live)fail((e as Error).message)}
      finally{if(live)timer=window.setTimeout(read,5000)}
    }
    void read()
    const visible=()=>{if(!document.hidden)bump(n=>n+1)}
    document.addEventListener('visibilitychange',visible)
    return ()=>{live=false;clearTimeout(timer);document.removeEventListener('visibilitychange',visible)}
  },[reload,offset])
  function done(){open(undefined);bump(n=>n+1);refresh();notify({text:'推送记录已更新'})}
  async function perform(op:string,params:object){
    try{await call(op,params);done()}
    catch(e){
      const problem=e as Error&{code?:string}
      if(problem.code==='confirm_immediate')ask({title:'确认恢复推送',text:problem.message,label:'确认立即发送',run:async()=>{await call(op,{...params,confirmImmediate:true});done()}})
      else notify({text:problem.message,alert:true})
    }
  }
  return <>
    <div className="push-bar record-title">
      <h2>我的推送</h2><span>{counts.waiting} 组等待结果　{counts.pending} 条投递中</span>
      {!!counts.attention&&<strong>{counts.attention} 条待处理</strong>}
      <button className="icon push" aria-label="刷新记录" onClick={()=>bump(n=>n+1)}><RefreshCw/></button>
      <button className="btn primary" onClick={()=>open({})}><Plus/>新建实验组</button>
    </div>
    {error&&<p role="alert" className="form-error">{error}</p>}
    {!page?.pushes?.length&&!error&&<div className="panel empty"><Inbox size={28}/><h3>{page?'暂无推送记录':'正在加载…'}</h3><p>提交时设置结果消息，或选择已经提交的实验一起汇总。</p></div>}
    {page?.pushes?.map(r=>{
      const count=r.members.filter(m=>!!m.result).length,total=r.members.length
      const changed={id:r.id,revision:r.revision}
      const canRearm=!!r.closedAt&&r.outcome!=='unreadable'&&r.events.every(t=>['delivered','simulated','cancelled'].includes(t.state))
      const canCancel=r.outcome==='unreadable'||!r.closedAt||r.events.some(t=>retryable(t)||(!t.receipt&&['pending','checking'].includes(t.state)))
      return <section key={r.id} className="panel push-record">
        <div className="push-bar"><h3 className="truncate" title={r.push.title}>{r.push.title}</h3>
          <span className="push-tag">{r.paused?'已暂停':r.outcome?outcomes[r.outcome]:'等待结果'}</span>
          <small className="push">{time(r.createdAt)}</small></div>
        <div className="push-route"><Bot size={16}/><span className="truncate" title={r.push.target}>{saved.find(t=>t.id===r.push.target)?.title||r.push.target}</span>
          <small>{r.push.wake?'自动唤醒':'仅入队'}</small></div>
        {!!total&&<><div className="push-bar push-progress"><progress value={count} max={total}/><small>{count} / {total} 项已有结果</small></div>
          <details><summary><span className="truncate">{r.members.slice(0,3).map(m=>m.name).join(' · ')}{total>3?' 等 '+total+' 项':''}</span>　查看详情</summary>
            <p className="muted">推送组 {r.id} · {r.push.target}</p>
            {r.members.map(m=><div key={m.id} className="push-bar member-result"><span className="truncate">{m.name}</span><small>{m.id}</small><b className="push">{m.status==='timeout_running'?'超时仍运行':statusName[m.result||m.status]||m.status}</b></div>)}
            {keys.filter(k=>r.push[k]).map(k=><p className="push-copy" key={k}><b>{eventNames[k]}</b>　{r.push[k]}</p>)}
          </details></>}
        {r.events.map(t=><div className={'delivery'+(retryable(t)?' needs':'')} key={t.id}>
          <div className="push-bar"><Clock3 size={16}/><b>{outcomes[t.kind]} · {deliveryNames[t.state]}</b><small>{time(t.updatedAt)}</small>
            <button className="link push" onClick={async()=>{try{show((await call('push-preview',{id:r.id,ticketId:t.id})).message||'')}catch(e){notify({text:(e as Error).message,alert:true})}}}>查看消息</button>
            {r.outcome!=='unreadable'&&retryable(t)&&<button className="link" onClick={()=>ask({title:'重试推送',text:t.state==='uncertain'?'上次投递结果不确定。请先核对目标会话，重发可能产生重复消息。':t.receipt?'已取得入队回执，仅重试唤醒原会话。':'向原目标重新投递这条消息。',label:t.state==='uncertain'?'已核对，仍要重发':'确认重试',run:async()=>{
              await call('push-retry',{...changed,ticketId:t.id,confirmDuplicate:t.state==='uncertain'});done()
            }})}>重试</button>}</div>
            <small>{t.detail}{t.nextAt?' · 下次检查 '+time(t.nextAt):''}{t.receipt?' · 回执 '+t.receipt:''}</small>
        </div>)}
        {r.closedAt&&!r.events.length&&<p className="muted">{r.outcome==='cancelled_push'?'已停止后续推送。':'该结果未设置消息，未发送。'}</p>}
        <div className="push-bar push-tools">
          {!!total&&(!r.closedAt||canRearm)&&<button className="link" onClick={()=>open({rule:r})}>{r.closedAt?'重新启用':'编辑分组与消息'}</button>}
          {!r.closedAt&&<button className="link" onClick={()=>perform('push-update',{...changed,pushPaused:!r.paused})}>{r.paused?'恢复推送':'暂停推送'}</button>}
          {canCancel&&<button className="link" onClick={()=>ask({title:'取消推送',text:'保留所有实验，停止后续推送。已排入 Codex 的消息无法撤回。',label:'确认取消推送',run:async()=>{await call('push-cancel',changed);done()}})}>取消推送</button>}
        </div>
      </section>
    })}
    {(pages.length>1||page?.nextOffset!=null)&&<div className="push-bar"><button className="btn" disabled={pages.length===1} onClick={()=>go(p=>p.slice(0,-1))}>上一页</button>
      <button className="btn" disabled={page?.nextOffset==null} onClick={()=>go(p=>[...p,page!.nextOffset!])}>下一页</button></div>}
    {edit&&<ExistingGroup demo={s.mode==='demo'} rule={edit.rule} close={()=>open(undefined)} done={()=>{go([0]);done()}}/>}
    {preview&&<Modal title="推送消息" close={()=>show('')}><pre className="push-copy">{preview}</pre></Modal>}
  </>
}
