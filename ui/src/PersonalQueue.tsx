import {useLayoutEffect,useRef,useState,type PointerEvent as ReactPointerEvent} from 'react'
import {ArrowDown,ArrowUp,ChevronDown,ChevronUp,CirclePause,Clock3,Ellipsis,GripVertical,LockKeyhole,Play,Settings2,Snowflake} from 'lucide-react'
import {call,refresh} from './bridge'
import {modeLabel,type Job,type PersonalQueueInfo} from './model'
import type {Action} from './Jobs'

type Props={info:PersonalQueueInfo;rows:Job[];act:Action;connected:boolean;menuId?:string;openMenu:(job:Job,box:DOMRect)=>void}

// Keep reordering inside the WebView. Native HTML drops can be rejected by
// the Windows host even when the drag began on this same page.
function useQueueDrag(rows:Job[],disabled:boolean,move:(job:Job,to:number)=>void){
  const [drag,show]=useState<{job:Job;to:number}|null>(null)
  const preview=useRef<HTMLDivElement>(null)
  const cancel=useRef<(()=>void)|null>(null)
  const skipClick=useRef(false)
  // Periodic snapshots with unchanged positions should not interrupt a drag.
  const order=rows.map(j=>j.id).join(',')
  useLayoutEffect(()=>()=>cancel.current?.(),[order,disabled])

  function begin(e:ReactPointerEvent<HTMLDivElement>,job:Job){
    if(e.button!==0||!e.isPrimary||cancel.current)return
    const target=e.target as Element
    skipClick.current=!!target.closest('.grip')
    if(disabled||target.closest('.private-actions')||(e.pointerType==='touch'&&!skipClick.current))return
    const row:HTMLDivElement=e.currentTarget
    const list=row.parentElement!,main=row.closest('main')!
    const {pointerId,clientX:startX,clientY:startY}=e
    const controller=new AbortController(),options={signal:controller.signal}
    let x=startX,y=startY,active=false,last=-1,frame=0
    row.setPointerCapture(pointerId)
    function destination(){
      const hit=document.elementFromPoint(x,y)?.closest<HTMLElement>('[data-personal]')
      return hit?.parentElement===list?Number(hit.dataset.personal):0
    }
    function update(){
      const to=destination()
      if(to!==last){last=to;show({job,to})}
      if(preview.current){
        const left=Math.max(8,Math.min(x+14,innerWidth-318))
        preview.current.style.transform='translate3d('+left+'px,'+(y>innerHeight-62?y-54:y+14)+'px,0)'
      }
      // Scroll long queues while the pointer rests near a viewport edge.
      const box=main.getBoundingClientRect()
      if(!frame&&to&&(y<box.top+36||y>box.bottom-36)){
        frame=requestAnimationFrame(()=>{
          frame=0
          if(y>=box.top+36&&y<=box.bottom-36)return
          const before=main.scrollTop
          main.scrollTop+=y<box.top+36?-9:9
          if(main.scrollTop!==before)update()
        })
      }
    }
    function stop(){
      controller.abort()
      cancelAnimationFrame(frame)
      cancel.current=null
      if(row.hasPointerCapture(pointerId))row.releasePointerCapture(pointerId)
      if(active)show(null)
    }
    cancel.current=stop
    row.addEventListener('pointermove',ev=>{
      if(ev.pointerId!==pointerId)return
      if(!(ev.buttons&1)){stop();return}
      x=ev.clientX;y=ev.clientY
      if(!active&&Math.hypot(x-startX,y-startY)<5)return
      active=skipClick.current=true
      update()
    },options)
    row.addEventListener('pointerup',ev=>{
      if(ev.pointerId!==pointerId)return
      x=ev.clientX;y=ev.clientY
      const to=active?destination():0
      stop()
      if(to)move(job,to)
    },options)
    const lost=(ev:PointerEvent)=>{if(ev.pointerId===pointerId)stop()}
    row.addEventListener('pointercancel',lost,options)
    row.addEventListener('lostpointercapture',lost,options)
    window.addEventListener('blur',stop,options)
    document.addEventListener('visibilitychange',stop,options)
    window.addEventListener('keydown',ev=>{if(ev.key==='Escape')stop()},options)
  }
  return {begin,drag,preview,skipClick}
}

export function PersonalQueue({info,rows,act,connected,menuId,openMenu}:Props){
  const [expanded,expand]=useState(false)
  const [settings,showSettings]=useState(false)
  const [busy,lock]=useState(false)
  const [error,report]=useState('')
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
  const sortable=!disabled&&rows.length>1
  const {begin,drag,preview,skipClick}=useQueueDrag(rows,!sortable,move)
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
    {!!rows.length&&<div className={'personal-list'+(sortable?' sortable':'')+(drag?' dragging':'')}
      onDragStart={e=>e.preventDefault()}>{visible.map((j,i)=>{
      const held=j.status==='held'
      const pos=i+1
      const marker=drag?.job.id===j.id?' moving':drag?.to===pos?(drag.job.personalPosition!>pos?' drop before':' drop after'):''
      return <div key={j.id} data-job={j.id} data-status={j.status} data-personal={pos}
        className={'personal-row'+marker+(menuId===j.id?' chosen':'')}
        onPointerDown={e=>begin(e,j)}
        onClick={e=>{if(!e.detail||!skipClick.current)act('details',j)}}>
        <span className="grip" title={sortable?'按住拖动排序，按 Esc 取消':'个人队列序号'}><GripVertical/><span>{pos}</span></span>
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
    <div ref={preview} hidden={!drag} className="queue-drag-preview" aria-hidden="true">
      <GripVertical/><span className="truncate">{drag?.job.name}</span>
      <b>{drag?.to?'移至第 '+drag.to+' 项':'松开取消'}</b>
    </div>
    <div className="table-note">
      <span>{rows.length?(rows.length>1?'拖动整行排序，单击查看详情。':'')+'释放名额后按顺序补位，跳过冻结项。':'暂无个人实验。继续提交的实验会在这里等待补位。'}</span>
      {rows.length>4&&<button className="link push" aria-expanded={expanded} data-action="expand-personal" onClick={()=>expand(!expanded)}>
        {expanded?<>收起列表<ChevronUp/></>:<>展开其余 {rows.length-4} 项<ChevronDown/></>}
      </button>}
    </div>
  </section>
}
