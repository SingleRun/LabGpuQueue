import {useState} from 'react'
import {ArrowUpCircle,CheckCircle2,Clock3,FileArchive,Monitor,PackageCheck,Radio,RefreshCw,ShieldCheck,Users} from 'lucide-react'
import {call} from './bridge'
import {inSlot,time,type Snapshot,type UpdateView} from './model'
import {Avatar} from './Jobs'

const labels:Record<string,string>={idle:'运行正常',scheduled:'已预约',waiting:'等待切换',checking:'正在验证新版',completed:'发布完成',cancelled:'已撤回',failed:'发布失败',rolled_back:'已回滚'}
export const beijing=(s:string)=>new Date(s).toLocaleString('zh-CN',{timeZone:'Asia/Shanghai',hour12:false,month:'short',day:'numeric',hour:'2-digit',minute:'2-digit'})
export function Updates({state:s,connected,restart}:{state:Snapshot;connected:boolean;restart:()=>void}){
  const [selected,select]=useState<{file:string;release:UpdateView}>()
  const [policy,setPolicy]=useState('idle')
  const [date,setDate]=useState('')
  const [busy,setBusy]=useState(false)
  const [error,fail]=useState('')
  const [feedback,report]=useState('')
  const u=s.update
  if(!u?.managed)return <div className="panel empty">请从已安装的共享看板打开系统更新。</div>
  const clients=u.clients??[]
  const online=clients.filter(c=>c.online)
  const waiting=['scheduled','waiting','checking'].includes(u.phase)
  const running=s.tasks.find(inSlot)
  const count=s.tasks.filter(j=>j.status==='queued'||j.status==='held').length
  const selectedRelease=selected?.release
  const due=policy==='schedule'&&date?new Date(date+':00+08:00'):null
  const disabled=!connected||busy
  async function action(op:string){
    setBusy(true);fail('');report('')
    try{
      if(op==='update-choose'){
        const r=await call(op)
        if(r.update){select({file:r.message||'',release:r.update});setPolicy('idle')}
        return
      }
      if(op==='update-publish'&&policy==='schedule'&&(!due||!Number.isFinite(+due)||+due<=Date.now()))
        throw new Error('请选择将来的北京时间。')
      const r=await call(op,op==='update-cancel'?{id:u?.target}:{id:selectedRelease?.target,due:due?.toISOString(),desktopOnly:policy==='desktop'})
      select(undefined);report(r.message||'操作成功')
    }catch(e){fail((e as Error).message)}finally{setBusy(false)}
  }
  const bad=['failed','rolled_back'].includes(u.phase)
  const sync=online.filter(c=>c.version===(c.kind==='mcp'?u.service:u.desktop)).length
  return <div className="updates">
    <section className="panel release-overview">
      <div className="release-icon"><ArrowUpCircle size={29}/></div>
      <div className="release-version"><h2>实验室GPU排队 <span>v{u.desktop}</span></h2>
        <div>调度服务与 MCP　v{u.service} <i/> 当前窗口　v{u.client}</div>
      </div>
      <span className={'release-status '+(bad?'bad':waiting?'pending':'')}>{waiting?<Clock3/>:<Radio/>}{labels[u.phase]||u.phase}</span>
    </section>
    <div className="update-layout">
      <section className="panel release-plan">
        <div className="panel-title"><PackageCheck/><h2>{waiting?'更新计划':'发布更新'}</h2>
          {u.restart&&<button className="link push" onClick={restart}>更新此窗口</button>}
        </div>
        {waiting?<div className="planned">
          <b>v{u.target} · {u.desktopOnly?'仅更新界面':'完整更新'}</b>
          <p>{u.phase==='scheduled'&&u.due?beijing(u.due)+'（北京时间）起等待空闲。':u.phase==='checking'?'正在核对队列、设备与服务连接。':u.desktopOnly?'正在切换桌面版本。':'当前名额释放后自动切换，候排顺序不变。'}</p>
          <div className="release-notes">{u.notes}</div>
          {u.phase!=='checking'&&<button className="btn" disabled={disabled} onClick={()=>action('update-cancel')}>撤回更新</button>}
        </div>:<>
          <button className={'file-picker'+(selected?' chosen':'')} disabled={disabled} onClick={()=>action('update-choose')} data-action="choose-release">
            {selected?<ShieldCheck/>:<FileArchive/>}
            <span><b className="truncate">{selected?selected.file:'选择新版 ZIP 文件'}</b>
              <small>{selected?'v'+selectedRelease?.target+' · 发布签名与文件校验通过':'使用首次安装时的发布公钥验证签名'}</small></span>
            <em>{selected?'更换':'浏览'}</em>
          </button>
          {selectedRelease&&<div className="release-notes">{selectedRelease.notes}</div>}
          <fieldset disabled={disabled} className="policies"><legend>更新方式</legend>
            {[
              ['idle','当前实验结束后更新','等名额释放，再切换服务、MCP 和界面。'],
              ['schedule','指定时间更新','到点后等待空闲，期间不打断实验。'],
              ['desktop','仅更新图形界面',selectedRelease?.desktopOnly?'兼容当前服务，实验和派发照常。':'仅适用于声明兼容的更新包。']
            ].map(([key,title,note])=><label key={key}>
              <input type="radio" name="policy" value={key} checked={policy===key} disabled={key==='desktop'&&!selectedRelease?.desktopOnly} onChange={()=>setPolicy(key)}/>
              <span><b>{title}</b><small>{note}</small></span>
            </label>)}
          </fieldset>
          {policy==='schedule'&&<label className="field">切换时间（北京时间）<input type="datetime-local" value={date} onChange={e=>setDate(e.target.value)}/></label>}
          <div className="release-actions"><span><ShieldCheck/>完整更新失败时自动回滚</span>
            <button className="btn primary" disabled={disabled||!selected||policy==='schedule'&&!date} onClick={()=>action('update-publish')} data-action="publish-release">{busy?<RefreshCw className="spin"/>:<ArrowUpCircle/>}发布更新</button></div>
        </>}
        {error?<div role="alert" className="form-error">{error}</div>:!waiting&&(feedback||u.message)&&<p role="status" className={bad?'release-error':'muted'}>{u.message||feedback}</p>}
      </section>
      <section className="panel release-load">
        <div className="panel-title"><Monitor/><h2>当前负载</h2></div>
        <div className="load-counts"><div><b>{online.length}</b>在线客户端</div><div><b>{running?1:0}</b>在用名额</div><div><b>{count}</b>候排任务</div></div>
        {running?<div className="release-job"><Avatar user={running.user}/><div><strong className="truncate">{running.name}</strong><small>{running.user} · {running.status==='ready'?'待确认':running.status==='paused'?'已暂停，保留名额中':'运行中'}</small></div></div>:<div className="release-job free"><CheckCircle2/>当前没有实验占用队列名额</div>}
        <div className="panel-title"><Users/><h2>客户端版本</h2><small className="push">{sync} / {online.length} 已同步</small></div>
        <div className="client-list">{!clients.length&&<p className="muted">等待客户端报告版本…</p>}
          {clients.map(c=>{
            const current=c.version===(c.kind==='mcp'?u.service:u.desktop)
            return <div key={c.session+'-'+c.pid} title={'会话 '+c.session+' · PID '+c.pid+' · 最近上报 '+time(c.lastSeen,true)}>
              <Avatar user={c.user}/><div><b className="truncate">{c.user}</b><small>{c.kind==='mcp'?'MCP':c.kind==='tray'?'托盘':'桌面'} · v{c.version}</small></div>
              <span className={!c.online?'':current?'current':'outdated'}>{!c.online?'离线':current?'已同步':c.kind==='mcp'?'待重连':'待重启'}</span>
            </div>
          })}</div>
        <p className="muted">同一账号可有多个会话。超过 25 秒未收到上报的客户端显示为离线。</p>
      </section>
    </div>
  </div>
}
