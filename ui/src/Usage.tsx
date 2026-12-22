import {memo,useMemo,useState,useRef,type KeyboardEvent} from 'react'
import {Activity, CalendarDays, CalendarRange, ChartColumn, ChevronDown, Clock3, Info, Timer} from 'lucide-react'
import {calendar,shift,asDay,level,stat,exact,type Snapshot,type Report} from './model'

const weekdays='日一二三四五六'
const ranges=['0','< 1 小时','1–4 小时','4–8 小时','≥ 8 小时']
const dayLabel=(d:string)=>Number(d.slice(5,7))+' 月 '+Number(d.slice(-2))+' 日'
export const Usage=memo(function Usage({report:r,mode,gpuError,year,chooseYear,loading}:{report:Report;mode:Snapshot['mode'];gpuError:boolean;year:number;chooseYear:(year:number)=>void;loading:boolean}){
  const demo=mode==='demo', local=mode==='readonly'
  const [showQueue,setQueue]=useState(demo)
  const queue=demo||(!local&&showQueue)
  const [picked,pick]=useState('')
  const [hover,setHover]=useState('')
  const ref=useRef<HTMLDivElement>(null)
  const {today,started}=r
  const {days,first,last,end,weeks,months}=useMemo(()=>calendar(today,year),[today,year])
  const sel=picked>=first&&picked<=end?picked:end
  const selected=hover||sel
  const rows=useMemo(()=>new Map(r.days.map(day=>[day.date,day])),[r.days])
  const metric=queue?'queueSeconds':'activeSeconds'
  const amount=(d:string)=>rows.get(d)?.[metric]??0
  const week=Array.from({length:7},(_,i)=>amount(shift(today,-i))).reduce((a,b)=>a+b,0)
  const period=r.days.filter(d=>d.date>=first&&d.date<=end&&d[metric]>0)
  const summary=[
    {name:queue?'今日占用':'今日活跃',icon:Timer,value:stat(amount(today)),tone:'blue'},
    {name:'近 7 天',icon:CalendarRange,value:stat(week),tone:'purple'},
    {name:year?year+' 年累计':'近 365 天累计',icon:ChartColumn,value:stat(period.reduce((n,d)=>n+d[metric],0)),tone:'teal'},
    {name:queue?'占用天数':'活跃天数',icon:CalendarDays,value:[period.length,'天'],tone:'orange'}
  ]
  function keyDown(e:KeyboardEvent){
    const delta:Record<string,number>={ArrowUp:-1,ArrowDown:1,ArrowRight:7,ArrowLeft:-7}
    const d=e.key==='Home'?first:e.key==='End'?end:e.key in delta?shift(sel,delta[e.key]):null
    if(!d)return
    e.preventDefault()
    const next=d<first?first:d>end?end:d
    setHover('');pick(next)
    ref.current?.querySelector<HTMLButtonElement>('[data-date="'+next+'"]')?.focus()
  }
  const known=selected>=started && selected<=end
  const current=rows.get(selected)
  return <div className="usage-page" data-metric={metric} aria-busy={loading}>
    {loading&&<div className="loading-period">正在读取所选周期…</div>}
    <div className="stat-row">{summary.map(({name,value,icon:Icon,tone})=><section key={name} className="panel stat">
      <div><span className={'tile '+tone}><Icon size={19}/></span>{name}</div>
      <strong>{value[0]}<small>{value[1]}</small></strong></section>)}</div>
    <section className={'panel heat '+(queue?'is-queue':'')}>
      <div className="panel-title"><h2>{queue?'队列占用时长':'GPU 活跃时长'}</h2>
        <div className="segments push" aria-label="时间指标">
          <button onClick={()=>setQueue(false)} aria-pressed={!queue} disabled={demo} title={demo?'体验队列不运行 CUDA':undefined}>GPU 活跃</button>
          <button onClick={()=>setQueue(true)} aria-pressed={queue} disabled={local} title={local?'安装共享服务后可用':undefined}>队列占用</button>
        </div>
        <label className="select"><select aria-label="统计周期" value={year} onChange={e=>{chooseYear(+e.target.value);pick('');setHover('')}}>
          <option value="0">近 365 天</option>{Array.from({length:5},(_,i)=>+today.slice(0,4)-i).map(y=><option key={y} value={y}>{y} 年</option>)}
        </select><ChevronDown size={14}/></label>
      </div>
      <p className="muted intro">{queue?'仅统计任务运行期间占用名额的时间，排队和待启动时间不计入。':'按本账号计算进程活跃的采样间隔估算，包含队列外计算。同一时段只计一次。'}</p>
      <div className="chart-scroll"><div className="heat-chart" ref={ref}>
        <div className="months" style={{gridTemplateColumns:'repeat('+weeks+',minmax(0,1fr))'}}>{months.map(m=><span key={m.week} style={{gridColumn:m.week+1,gridRow:1}}>{m.name}</span>)}</div>
        <div className="weekdays">{['一','','三','','五','','日'].map((n,i)=><span key={i}>{n?'周'+n:''}</span>)}</div>
        <div className="squares" style={{gridTemplateColumns:'repeat('+weeks+',minmax(0,1fr))'}} onKeyDown={keyDown} onMouseLeave={()=>setHover('')}>
          {days.map(d=>{
            if(d<first||d>last||d>today)return <span key={d}/>
            const title=d+'　'+(d<started?'暂无采样记录':exact(amount(d)))
            return <button key={d} data-date={d} className={d<started?'unknown':'l'+level(amount(d))} tabIndex={sel===d?0:-1}
              aria-label={title} title={title} aria-pressed={d===sel} onMouseEnter={()=>setHover(d)} onClick={()=>pick(d)}/>
          })}
        </div>
      </div></div>
      <div className="heat-foot"><span>{local?'仅保留本次窗口的记录':demo?'个人体验数据':'自 '+started+' 起 · 北京时间'}</span>
        <div>{ranges.map((v,i)=><span key={i}><i className={'l'+i}/>{v}</span>)}</div></div>
    </section>
    <section className="panel date-panel" aria-live="polite">
      <div><div className="date"><CalendarDays size={18}/>{dayLabel(selected)}<span>星期{weekdays[asDay(selected).getUTCDay()]}</span></div>
        <p className="muted">{known?'悬停预览，点击固定日期':'这一天没有采样记录'}</p></div>
      <div><label><Activity size={15}/>GPU 活跃</label><strong>{known&&!demo?exact(current?.activeSeconds??0):'—'}</strong></div>
      <div><label><Clock3 size={15}/>队列占用</label><strong>{known&&!local?exact(current?.queueSeconds??0):'—'}</strong></div>
    </section>
    <div className="footnote"><Info size={15}/>{r.warning||(!queue&&gpuError?'GPU 采样中断，暂时只显示已有记录。':local?'当前为只读监测，退出看板后本次采样会清空。安装共享服务后可以持续记录。':demo?'体验环境仅统计队列占用时间，数据不会计入正式队列。':queue?'队列占用包含实验运行和暂停时保留名额的时间，不含排队、待启动和冻结时间。':'空心格表示开始采集前的日期。GPU 活跃和队列占用可能重叠，请分别查看。')}</div>
  </div>
})
