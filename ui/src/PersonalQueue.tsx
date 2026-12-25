import {useRef,useState} from 'react'
import {ArrowDown,ArrowUp,ChevronDown,ChevronUp,CirclePause,Clock3,Ellipsis,GripVertical,LockKeyhole,Play,Settings2,Snowflake} from 'lucide-react'
import {call,refresh} from './bridge'
import {modeLabel,type Job,type PersonalQueueInfo} from './model'
import type {Action} from './Jobs'

type Props={info:PersonalQueueInfo;rows:Job[];act:Action;connected:boolean;menuId?:string;openMenu:(job:Job,box:DOMRect)=>void}
export function PersonalQueue({info,rows,act,connected,menuId,openMenu}:Props){
  const [expanded,expand]=useState(false)
  const [settings,showSettings]=useState(false)
  const [busy,lock]=useState(false)
  const [error,report]=useState('')
  const source=useRef<Job|null>(null)
  const [over,highlight]=useState('')
  const disabled=busy||!connected
  const visible=expanded?rows:rows.slice(0,4)
  async function change(op:string,data:object){
    if(disabled)return
    lock(true);report('')
    try{await call(op,data)}
    catch(e){report((e as Error).message);refresh()}
    finally{lock(false)}
  }
  function move(j:Job,to:number){
    if(to!==j.personalPosition)void change('move-to',{id:j.id,position:to,expectedPosition:j.personalPosition,expectedPersonal:true})
  }
  function stopDrag(){source.current=null;highlight('')}
  return <section id="personal-queue" className="panel personal" aria-label="我的实验队列">
    <div className="panel-title">
      <h2>我的实验队列</h2><span className="count">{info.count} / {info.limit}</span>
      <span className="private-label"><LockKeyhole/>仅自己可见</span>
      <button className="link push" data-action="queue-settings" aria-expanded={settings} onClick={()=>showSettings(!settings)}>
        <Settings2/>异常处理</button>
      <button className={'btn queue-toggle'+(info.paused?' primary':'')} data-action="queue-toggle" disabled={disabled}
        title="只影响后续补位，已进入公共队列和正在运行的实验不受影响。"
        onClick={()=>change('personal-queue',{queuePaused:!info.paused})}>
        {info.paused?<><Play/>恢复补位</>:<><CirclePause/>暂停补位</>}
      </button>
    </div>
    {settings&&<fieldset className="queue-options" disabled={disabled}>
      <legend>失败、超时或中断后，保留倒计时到期时</legend>
      {[false,true].map(value=><label key={String(value)}>
        <input type="radio" name="failurePolicy" value={value?'continue':'pause'} checked={info.continueOnFailure===value}
          onChange={()=>change('personal-queue',{continueOnFailure:value})}/>
        {value?'冻结原任务，继续后续实验':'冻结原任务，暂停后续实验（默认）'}
      </label>)}
      <p>若超时命令仍在运行，到期时会先停止命令及其子进程。命令和日志会保留。</p>
    </fieldset>}
    {error&&<div className="form-error" role="alert">{error}</div>}
    {info.paused&&<p className="queue-alert" role="status"><CirclePause/>已暂停自动补位。点击「恢复补位」后，首个未冻结的实验才会继续排队。</p>}
    {!!rows.length&&<div className="personal-list">{visible.map((j,i)=>{
      const held=j.status==='held'
      const pos=i+1
      return <div key={j.id} data-job={j.id} data-status={j.status} data-personal={pos}
        className={'personal-row'+(over===j.id?' drop':'')+(menuId===j.id?' chosen':'')}
        onClick={()=>act('details',j)}
        onDragOver={e=>{if(!source.current||disabled)return;e.preventDefault();e.dataTransfer.dropEffect='move';highlight(j.id)}}
        onDrop={e=>{if(!source.current)return;e.preventDefault();move(source.current,pos);stopDrag()}}>
        <span className="grip" draggable={!disabled&&rows.length>1} title="拖动调整个人顺序，也可使用右侧上下箭头"
          onClick={e=>e.stopPropagation()} onDragStart={e=>{source.current=j;e.dataTransfer.effectAllowed='move';e.dataTransfer.setData('text/plain',j.id)}}
          onDragEnd={stopDrag}><GripVertical/><span>{pos}</span></span>
        <button className="job-name truncate" title={j.name+' · '+j.id}><span className="truncate">{j.name}</span></button>
        <span className="private-kind">{modeLabel(j)}</span>
        <span className={'private-state'+(held?' frozen':'')}>{held?<Snowflake/>:<Clock3/>}
          {held?'已冻结':j.pauseOnTurn?'轮到时暂停':info.paused?'等待恢复补位':'等待进入公共队列'}</span>
        <div className="private-actions" onClick={e=>e.stopPropagation()}>
          <button className="icon tiny" data-move="up" title="上移一项" aria-label={'上移 '+j.name} disabled={disabled||!i} onClick={()=>move(j,pos-1)}><ArrowUp/></button>
          <button className="icon tiny" data-move="down" title="下移一项" aria-label={'下移 '+j.name} disabled={disabled||pos===rows.length} onClick={()=>move(j,pos+1)}><ArrowDown/></button>
          <button className="icon tiny" data-menu={j.id} aria-label={j.name+' 的操作'} aria-expanded={menuId===j.id}
            onClick={e=>openMenu(j,e.currentTarget.getBoundingClientRect())}><Ellipsis/></button>
        </div>
      </div>
    })}</div>}
    <div className="table-note">
      <span>{rows.length?'释放名额后，按顺序补到公共队尾，跳过冻结项。':'暂无个人实验。继续提交的实验会在这里等待补位。'}</span>
      {rows.length>4&&<button className="link push" aria-expanded={expanded} data-action="expand-personal" onClick={()=>expand(!expanded)}>
        {expanded?<>收起列表<ChevronUp/></>:<>展开其余 {rows.length-4} 项<ChevronDown/></>}
      </button>}
    </div>
  </section>
}
