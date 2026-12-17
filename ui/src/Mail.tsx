import {useRef,useState,type FormEvent} from 'react'
import {BadgeCheck,ChevronRight,Mail,MailCheck,Send,ShieldCheck} from 'lucide-react'
import {call} from './bridge'
import type {Job,MailSelection,MailView,Snapshot} from './model'

export const defaultMail={finish:false,ready:false,success:true,failure:true,timeout:true,cancelled:false}
type Draft=typeof defaultMail
export function mailSelection(d:Draft):MailSelection|undefined{
  if(!d.finish&&!d.ready)return
  return {ready:d.ready,success:d.finish&&d.success,failure:d.finish&&d.failure,timeout:d.finish&&d.timeout,cancelled:d.finish&&d.cancelled}
}
export function MailOptions({mail,manual,value:d,change,settings}:{
  mail?:MailView|null;manual:boolean;value:Draft;change:(v:Draft)=>void;settings:()=>void
}){
  const enabled=!!(mail?.enabled&&mail.bound)
  function option(key:keyof Draft,text:string){
    return <label className="mail-option"><input type="checkbox" name={'notify-'+key} checked={d[key]}
      disabled={!enabled&&!d[key]} onChange={e=>change({...d,[key]:e.target.checked})}/>{text}</label>
  }
  return <section className="mail-options" aria-label="邮件提醒">
    <div className="mail-options-top"><Mail size={16}/><strong>邮件提醒</strong>
      <button className="link" type="button" data-action="mail-settings" onClick={settings}>
        <span className="truncate">{!mail?.enabled?'发件服务未启用':mail.address?'接收邮箱　'+mail.address:'绑定收件邮箱'}</span><ChevronRight size={14}/>
      </button>
    </div>
    {option('finish','任务结束时发送邮件')}
    {d.finish&&<div className="mail-events">
      {option('success',manual?'实验名额已释放':'实验成功完成')}
      {option('failure','实验运行失败或中断')}
      {option('timeout','实验运行超时')}
      {option('cancelled','任务被取消')}
    </div>}
    {option('ready','排队结束，轮到我时发送邮件')}
    {mail?.simulated&&<p className="muted">体验模式仅模拟发送</p>}
  </section>
}

export function MailDelivery({job}:{job:Job}){
  const options=job.notify
  if(!job.mine||!options)return null
  const names:Record<string,string>={pending:'等待发送',sent:'发件服务器已接收',simulated:'已模拟发送',failed:'发送失败',skipped:'提醒已失效'}
  const events=[options.success&&(job.kind==='manual'?'释放':'成功'),options.failure&&'失败或中断',options.timeout&&'超时',options.cancelled&&'取消'].filter(Boolean)
  return <div className="mail-summary"><Mail size={15}/><div>
    {options.ready&&<p>轮到我时　{names[job.readyDelivery||'']||(job.endedAt?'未触发':'已开启')}</p>}
    {!!events.length&&<p>任务结束时（{events.join('、')}）　{names[job.finishDelivery||'']||(job.endedAt?'未触发':'已开启')}</p>}
  </div></div>
}

export function MailSettings({state:s,back,lock,label}:{state:Snapshot;back:()=>void;lock:(busy:boolean)=>void;label:string}){
  const m=s.mail
  const [admin,select]=useState(false)
  const [address,setAddress]=useState('')
  const [code,setCode]=useState('')
  const [sender,setSender]=useState(m?.sender??'')
  const [busy,setBusy]=useState(false)
  const [confirm,ask]=useState('')
  const [error,fail]=useState('')
  const [notice,show]=useState('')
  const secret=useRef<HTMLInputElement>(null)
  const managing=admin&&s.admin
  function reset(){ask('');fail('');show('')}
  async function run(op:string,params:object={},message=''){
    if(busy)return
    reset();setBusy(true);lock(true)
    try{
      await call(op,params)
      show(message)
      if(op==='mail-code'){setAddress('');setCode('')}
      if(op==='mail-confirm'||op==='mail-remove')setCode('')
      if(op==='mail-clear')setSender('')
    }catch(e){fail((e as Error).message)}
    finally{if(secret.current)secret.current.value='';setBusy(false);lock(false)}
  }
  function send(e:FormEvent){
    e.preventDefault()
    if(managing)void run('mail-set',{address:sender.trim(),mailSecret:secret.current?.value},'发件设置已保存，可发送测试邮件。')
    else if(address.trim())void run('mail-code',{address:address.trim()})
    else if(code)void run('mail-confirm',{verification:code},'收件邮箱已验证')
  }
  const test=managing&&!!m?.sender
  const remove=managing?'mail-clear':'mail-remove'
  return <div className="mail-settings">
    {s.admin&&m&&<div className="segments mail-tabs">
      <button aria-pressed={!managing} disabled={busy} onClick={()=>{reset();select(false)}}><Mail size={15}/>我的收件邮箱</button>
      <button aria-pressed={managing} disabled={busy} onClick={()=>{reset();select(true)}}><ShieldCheck size={15}/>全局发件邮箱</button>
    </div>}
    {!m?<div className="instruction">邮件提醒由共享调度服务发送。请管理员安装或更新共享服务后，再来设置收件邮箱。</div>:
      <>
        {m.simulated&&<div className="mail-preview">体验模式仅模拟发送，请用示例地址体验。无需填写真实密码。</div>}
        {m.warning&&<div className="form-error">{m.warning}</div>}
        {managing?<form key="sender" autoComplete="off" onSubmit={send}>
          <div className="mail-identity"><span><ShieldCheck/></span><div><b>北京工业大学邮件系统</b><p>smtp.bjut.edu.cn　·　465　·　SSL/TLS</p></div></div>
          <label className="field">发件邮箱<input type="email" name="sender" required maxLength={254} value={sender} disabled={busy||m.simulated}
            placeholder="完整的学校邮箱地址" onChange={e=>setSender(e.target.value)}/></label>
          {!m.simulated&&<><label className="field">客户端专用密码<input name="mailSecret" type="password" autoComplete="new-password" ref={secret} disabled={busy}
            placeholder={m.sender?'更换发件设置时，请重新输入专用密码':'请填写为本应用生成的专用密码'} maxLength={256} required/></label>
            <p className="mail-note">在学校邮箱的「安全设置 → 客户端专用密码」中单独生成。密码由调度服务加密保存，所有成员共用此发件邮箱。</p></>}
          <div className="mail-buttons">
            {!m.simulated&&<button type="submit" disabled={busy} className="btn primary">保存发件设置</button>}
            {test&&<button type="button" className="btn" disabled={busy||sender!==m.sender} data-action="mail-test" onClick={()=>run('mail-test')}><Send/>发送测试邮件</button>}
          </div>
          {test&&<p className="mail-note" role="status">测试邮件仅发送到已保存的发件邮箱。{m.test&&<b>　{m.test}</b>}</p>}
        </form>:<>
          <div className="mail-identity"><span>{m.bound?<BadgeCheck/>:<MailCheck/>}</span>
            <div><b>{m.bound?m.address:'绑定收件邮箱'}</b><p>{m.bound?'已验证 · 提交实验时可单独选择提醒事件':'验证后，桌面和 Agent 提交的任务都可以使用。'}</p></div>
          </div>
          {!m.enabled?<p className="mail-note">{s.admin?'请先在「全局发件邮箱」中配置学校邮箱。':'发件服务尚未启用。请管理员以管理员身份运行看板并配置发件邮箱。'}</p>:
            <form key="recipient" autoComplete="off" onSubmit={send}>
              <label className="field">{m.bound?'更换收件邮箱':'收件邮箱'}
                <div className="inline"><input name="address" type="email" value={address} disabled={busy} maxLength={254}
                  onChange={e=>setAddress(e.target.value)} placeholder="请输入你本人的邮箱地址"/>
                  <button className="btn" type="submit" data-action="mail-code" disabled={busy||!address.trim()}>获取验证码</button></div>
              </label>
              {m.challenge&&<>
                <p className="mail-note" role="status">{m.challenge}　{m.feedback}　10 分钟内有效</p>
                {m.demoCode&&<p className="mail-preview">模拟验证码　<b data-demo-code>{m.demoCode}</b></p>}
                <label className="field">邮箱验证码<div className="inline">
                  <input name="verification" maxLength={6} inputMode="numeric" value={code} autoComplete="one-time-code" disabled={busy} placeholder="6 位数字" onChange={e=>setCode(e.target.value.replace(/\D/g,''))}/>
                  <button className="btn primary" data-action="mail-confirm" type="button" disabled={busy||code.length!==6} onClick={()=>run('mail-confirm',{verification:code},'收件邮箱已验证')}>确认绑定</button>
                </div></label>
              </>}
              <p className="mail-note">仅向你验证的地址发送提醒。邮件包含任务名称、编号与状态，不包含命令和日志。更换或解绑后，原任务的后续邮件将停止发送。</p>
            </form>}
        </>}
        {notice&&<p className="mail-notice" role="status"><BadgeCheck size={16}/>{notice}</p>}
        {error&&<div className="form-error" role="alert">{error}</div>}
      </>}
    <div className="modal-actions">
      {m&&(managing?test&&!m.simulated:m.bound)&&<button type="button" className={'btn '+(confirm===remove?'danger':'')} data-action={remove} disabled={busy}
        onClick={()=>confirm===remove?run(remove,{},managing?'全局发件设置已清除':'收件邮箱已解绑'):ask(remove)}>
        {confirm===remove?'确认':''}{managing?'清除全局发件设置':'解绑邮箱'}</button>}
      <button type="button" className="btn push" disabled={busy} onClick={back}>{label}</button>
    </div>
  </div>
}
