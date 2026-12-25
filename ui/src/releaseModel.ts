import type {ReleaseNote,UpdateView} from './model'

export type ReleaseNotice={kind:'scheduled'|'waiting'|'checking'|'ready'|'completed';version:string;id:string}
export type Edition=ReleaseNote & {key:string;upcoming?:boolean}
export const pending=(u?:UpdateView|null)=>!!u?.managed && !!u.target && ['scheduled','waiting','checking'].includes(u.phase)

// A reservation, a waiting release and the installed result are separate notifications.
// Older servers have no noticeId, so include their due time and scope in the fallback.
export function releaseNotice(u:UpdateView|null|undefined,installed:boolean):ReleaseNotice|null{
  if(!u?.managed)return null
  if(pending(u))return {
    version:u.target!,kind:u.phase as 'scheduled'|'waiting'|'checking',
    id:[u.phase,u.target,u.noticeId||u.due||'',u.desktopOnly?'desktop':'full'].join('/')
  }
  if(!installed||!u.desktop)return null
  if(u.restart)return {version:u.desktop,kind:'ready',id:'ready/'+u.desktop}
  if(u.phase==='completed'&&u.target===u.desktop)
    return {version:u.desktop,kind:'completed',id:'completed/'+u.desktop+'/'+(u.desktopOnly?'desktop':'full')}
  return null
}

export function editions(current:string,catalog:ReleaseNote[],u?:UpdateView|null):Edition[]{
  const rows=new Map<string,Edition>()
  const add=(item:ReleaseNote)=>{
    const prior=rows.get(item.version)
    rows.set(item.version,{version:item.version,key:item.version,date:item.date||prior?.date,
      notes:item.notes||prior?.notes,tip:item.tip||prior?.tip})
  }
  catalog.forEach(add)
  u?.history?.forEach(add)
  if(current&&!rows.has(current))add({version:current})
  if(u?.managed&&u.desktop){
    const completed=u.phase==='completed'&&u.target===u.desktop
    if(!rows.has(u.desktop)||completed)add({version:u.desktop,notes:completed?u.notes:null})
  }
  const result=[...rows.values()].sort((a,b)=>b.version.localeCompare(a.version,'en',{numeric:true}))
  // A full update can follow a desktop-only publication of the very same version.
  if(u&&pending(u))result.unshift({version:u.target!,key:'plan/'+u.target,upcoming:true,notes:u.notes})
  return result
}

// Signed notes are plain text. Keep arbitrary legacy text intact, including long single lines.
export function noteContent(notes?:string|null){
  const lines=(notes||'').split(/\r\n?|\n/).map(x=>x.trim()).filter(Boolean)
  const title=lines.length>1&&lines[0].length<=48&&!lines[0].includes(' · ')?lines.shift()!:'版本更新'
  const changes=lines.map(line=>{
    const split=line.indexOf(' · ')
    return split>0&&split<=40?{heading:line.slice(0,split),text:line.slice(split+3)}:{heading:'',text:line}
  })
  return {title,changes,summary:title==='版本更新'?lines[0]||'':title}
}

const dateFormat=new Intl.DateTimeFormat('zh-CN',{timeZone:'Asia/Shanghai',hourCycle:'h23',
  month:'2-digit',day:'2-digit',hour:'2-digit',minute:'2-digit'})
export function releaseTime(due?:string|null,short=false){
  if(!due||!Number.isFinite(Date.parse(due)))return ''
  const {month,day,hour,minute}=Object.fromEntries(dateFormat.formatToParts(new Date(due)).map(p=>[p.type,p.value]))
  return (short?month+'/'+day:Number(month)+' 月 '+Number(day)+' 日')+' '+hour+':'+minute
}

export function rollout(u:UpdateView){
  const date=releaseTime(u.due)
  if(u.phase==='checking')return {label:'正在验证',when:'正在核对队列、设备与服务连接',impact:'队列已经保存',text:'切换期间暂时无法修改任务，连接恢复后可继续操作。'}
  if(u.desktopOnly)return {label:'仅更新界面',when:date&&u.phase==='scheduled'?date+'（北京时间）':'正在切换看板版本',
    impact:'实验和派发照常进行',text:'仅更新看板，调度服务、MCP 和实验终端继续使用原版本。'}
  if(u.phase==='scheduled'&&date)return {label:'即将推送',when:date+' 起（北京时间）',
    impact:'更新不会打断实验',text:'到点后暂停派发，等当前实验释放名额再更新。排队顺序不变。'}
  return {label:'等待空闲',when:'当前实验释放名额后更新',impact:'更新不会打断实验',
    text:'已暂停派发新任务。仍可排队，更新后排队顺序不变。'}
}
