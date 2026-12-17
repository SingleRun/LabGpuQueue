import {memo,useId,useMemo,useState,useSyncExternalStore} from 'react'
import {connected,maxGap,readings,subscribeMeter} from './telemetry'
import {Activity, Cpu, MemoryStick, Thermometer, Zap} from 'lucide-react'
import {chipStep,pct,type Gpu} from './model'

export function Brand(){
  return <svg className="brand" viewBox="0 0 44 44" fill="none" aria-hidden="true">
    <defs><linearGradient id="b" x2=".9" y2="1"><stop stopColor="#5c9eff"/><stop offset="1" stopColor="#2453ec"/></linearGradient></defs>
    <rect x="1" y="1" width="42" height="42" rx="12" fill="url(#b)"/>
    <path d="M10 27l10.3 5.8q1.7 1 3.4 0L34 27" stroke="#b6e2ff" strokeWidth="2.7" strokeLinecap="round"/>
    <path d="M10 21l10.3 5.8q1.7 1 3.4 0L34 21" stroke="white" strokeWidth="2.7" strokeLinecap="round"/>
    <path d="M10.2 14.5 20.4 9a3.5 3.5 0 013.2 0l10.2 5.5a1.2 1.2 0 010 2L23.6 22a3.5 3.5 0 01-3.2 0l-10.2-5.5a1.2 1.2 0 010-2" fill="white"/>
  </svg>
}

// Interpolate once. Stable samples reuse the same three SVG stops and static artwork.
const palette=Array.from({length:31},(_,step)=>{
  const cool=[0x54bbff,0x397aff,0x5744ea],mid=[0xbbacff,0x9863ee,0x6552d8]
  const warm=[0xffd079,0xf88728,0xda5015],hot=[0xff8d76,0xf53d45,0xb61338]
  const [a,b,f]=step<7?[cool,mid,step/7] as const:step<15?[mid,warm,(step-7)/8] as const:[warm,hot,(step-15)/15] as const
  return a.map((color,i)=>{
    const rgb=[16,8,0].map(n=>Math.round(((color>>n)&255)*(1-f)+((b[i]>>n)&255)*f))
    return 'rgb('+rgb.join(',')+')'
  })
})
const Chip=memo(function Chip({step}:{step:number}){
  const colors=palette[step]
  return <svg viewBox="0 0 400 212" aria-hidden="true" className="chip" data-step={step}>
    <defs><linearGradient id="face" x1="0" y1="0" x2=".82" y2=".95">
      <stop stopColor={colors[0]}/><stop offset=".44" stopColor={colors[1]}/><stop offset="1" stopColor={colors[2]}/>
    </linearGradient></defs>
    <ChipArtwork/>
  </svg>
})

// Vector artwork stays sharp on high-DPI remote desktops.
const ChipArtwork=memo(function ChipArtwork(){
  const trace=[
    'M-7 74H78L133 102H220','M-7 59H93L150 88H217','M34 9L92 39H158L202 61',
    'M-8 169H65L116 142H182L230 118','M35 205L102 169H165L241 129',
    'M134 225L196 194V174L256 144','M400 156H347L302 132',
    'M412 98H355L316 117','M404 42H363L298 75','M259 -10V25L229 42',
    'M391 -6L296 43V58L276 68','M428 200H378L320 171H293L261 153',
    'M382 215L347 196H296L245 171','M10 122H44L71 108H156L213 79',
    'M409 18H354L308 41','M174 -10V13L227 40','M69 210H127L161 192V179L194 162'
  ]
  return <>
    <defs>
      <pattern id="micro" width="15" height="15" patternUnits="userSpaceOnUse"><circle cx="2" cy="2" r=".85" fill="#769bea" opacity=".34"/></pattern>
      <linearGradient id="glass" x1="0" y1="0" x2=".84" y2="1"><stop stopColor="white"/><stop offset=".52" stopColor="#dcefff"/><stop offset="1" stopColor="#97bdff"/></linearGradient>
      <linearGradient id="bevel" x1="0" x2="1" y2=".15"><stop stopColor="#81aeff"/><stop offset=".47" stopColor="#395ff3"/><stop offset=".49" stopColor="#2d4fd9"/><stop offset="1" stopColor="#658dfb"/></linearGradient>
      <linearGradient id="metal" x2=".5" y2="1"><stop stopColor="#a1cfff"/><stop offset=".54" stopColor="#f2fbff"/><stop offset="1" stopColor="#668ded"/></linearGradient>
      <linearGradient id="artFade"><stop stopColor="white" stopOpacity="0"/><stop offset=".34" stopColor="white"/></linearGradient>
      <mask id="circuit"><rect width="400" height="212" fill="url(#artFade)"/></mask>
      <filter id="shade" x="-60%" y="-60%" width="220%" height="220%"><feGaussianBlur stdDeviation="12"/></filter>
      <path id="base" d="M122 100Q112 95 122 90L216 42Q225 37 235 42L329 90Q339 95 329 100L235 150Q225 155 215 150Z"/>
      <path id="edge" d="M117 95V108Q117 111 123 114L215 163Q225 168 235 163L329 114Q334 111 334 108V95L225 145Z"/>
      <path id="pin" d="M0 0L-11 5.8V12L-16 14.6" stroke="url(#metal)" strokeWidth="3.8" fill="none" strokeLinejoin="round" strokeLinecap="round"/>
    </defs>
    <g mask="url(#circuit)">
      <rect width="400" height="212" fill="url(#micro)"/>
      <g stroke="#86acfb" strokeWidth="1.15" fill="none" opacity=".58">{trace.map(d=><path key={d} d={d}/>)}</g>
      {[[92,39],[116,142],[161,192],[65,169],[296,43],[354,18],[347,156],[378,200],[196,194],[259,25],[71,108],[150,88],[355,98],[320,171],[133,102]].map(([x,y])=><circle key={x+'-'+y} cx={x} cy={y} r="2.65" stroke="#81abff" strokeWidth="1.4" fill="#f3fbff"/>)}
    </g>
    <use href="#base" y="36" fill="#3969ea" opacity=".34" filter="url(#shade)"/>
    <use href="#edge" y="11" fill="url(#bevel)" opacity=".65"/>
    <use href="#base" y="11" fill="url(#glass)" stroke="white" strokeWidth="2"/>
    {[0,1].map(i=><g key={i} transform={i?'translate(450 0) scale(-1 1)':''}>
      {Array.from({length:16},(_,i)=><use key={i} href="#pin" x={129+i*5.5} y={114+i*2.94}/>)}
    </g>)}
    <use href="#edge" y="-1" fill="url(#bevel)"/>
    <use href="#base" y="-1" fill="url(#glass)" stroke="#f5fbff" strokeWidth="2"/>
    <use href="#base" transform="translate(225 93) scale(.901) translate(-225 -95)" fill="none" stroke="#7fa8ff" strokeWidth="1.2"/>
    <g transform="translate(225 86) scale(.82) translate(-225 -95)">
      <use href="#edge" y="-7" fill="url(#bevel)"/>
      <use href="#base" y="-7" fill="url(#face)" stroke="#b1e7ff" strokeWidth="2.2"/>
      <use href="#base" transform="translate(225 88) scale(.9) translate(-225 -95)" fill="none" stroke="#b0e3ff" opacity=".5" strokeWidth="1.4"/>
      <path d="M143 84L215 47Q225 42 235 47L280 70L194 116Z" fill="#a7eaff" opacity=".14"/>
      <g transform="matrix(.93 -.48 .92 .49 225 91)">
        <text x="0" y="8" textAnchor="middle" fontFamily="Segoe UI,Arial,sans-serif" fontSize="37" fontWeight="750" letterSpacing="1.7" fill="white">GPU</text>
      </g>
    </g>
  </>
})

const windowsHint='Windows 最忙 GPU 引擎的忙碌时间占比，包含桌面绘图。可与任务管理器中同一张显卡对照。'
function Utilization({value}:{value:number}){
  return <div data-metric="gpu" title={windowsHint}>
    <label><Activity/>GPU 利用率</label>
    <strong>{value<0?'—':<>{value}<small>%</small></>}</strong>
    <div className="meter"><i style={{width:pct(value)+'%'}}/></div>
  </div>
}

export function Device({gpu:g,demo}:{gpu:Gpu|null;demo:boolean}){
  const healthy=g && !g.error
  const show=healthy && !demo
  const series=useSyncExternalStore(subscribeMeter,readings)
  const data=show && series.uuid===g.uuid?series:undefined
  const reading=data?.windows.at(-1)
  const load=reading?.value??-1
  const liveStatus=!g?'正在检测':g.error?'监测中断':demo?'CPU 体验':
    reading && load>=0?'近 '+reading.seconds+' 秒':g.counterWarning?'暂不可用':'采样中'
  const avg=g?.averagePercent
  const windowSeconds=g?.windowSeconds||60
  const vram=data?.mem.at(-1)?.value??-1
  const memory=(n:number)=>Number((n/1024).toFixed(1))
  return <section className="hero" aria-label="GPU 实时状态">
    <Chip step={show?chipStep(g.powerWatts,g.temperature):0}/>
    <div className="hero-body">
      <div className="deviceLine"><span className="deviceId" title={g?.pciBusId?'PCI '+g.pciBusId:undefined}><Cpu size={16}/> {demo?'模拟设备':'GPU'}</span>
        <span className={'deviceLive '+(!healthy||(!demo&&load<0)?'unavailable':'')} data-source={show?'windows':undefined} title={show?windowsHint:undefined}><i/>{liveStatus}</span>
        {show&&<span className="device-average" title="整卡与进程均值均使用 Windows GPU 引擎数据。">整卡 {windowSeconds} 秒均值 <b>{avg!=null?avg+'%':g.counterWarning&&g.utilizationSource!=='windows'?'—':'采样中'}</b></span>}
      </div>
      <h2>{demo?'个人体验队列':healthy?g.name:'GPU 设备'}</h2>
      {demo?<p className="muted hero-note">仅用于验证排队及命令执行，已对实验隐藏 CUDA 设备。</p>:g?.error?<p className="hero-note">{g.error}</p>:
      <div className="metrics" title="芯片颜色随功耗和温度变化，约 300 W 或 70 °C 为橙色，85 °C 及以上为红色">
        <Utilization value={load}/>
        <div data-metric="memory"><label><MemoryStick/>显存占用</label><strong>{vram<0?'—':memory(g!.usedMiB)}<small>{vram>=0?' / '+memory(g!.totalMiB):''} GiB</small></strong>
        <div className="meter purple"><i style={{width:pct(vram)+'%'}}/></div></div>
        <div data-metric="temperature"><label><Thermometer/>温度</label><strong>{show?g.temperature??'—':'—'}<small>°C</small></strong></div>
        <div data-metric="power"><label><Zap/>功耗</label><strong>{show?g.powerWatts??'—':'—'}<small>W</small></strong></div>
      </div>}
    </div>
  </section>
}

const lines=[
  {k:'windows',label:'GPU 利用率',color:'var(--blue)',hint:windowsHint},
  {k:'mem',label:'显存占比',color:'var(--purple)',hint:'已用显存占总容量的比例。'},
  {k:'busy',label:'显存读写忙碌率',color:'var(--green)',hint:'驱动采样期间显存发生读写的时间占比。'}
] as const
type Trace=typeof lines[number]['k']
const preference='monitor.traces.v1'
function selectedTraces():Trace[]{
  try{
    const stored=JSON.parse(localStorage.getItem(preference)??'null')
    if(Array.isArray(stored))return lines.filter(l=>stored.includes(l.k)).map(l=>l.k)
  }catch{/* An unavailable profile must not prevent monitoring. */}
  return lines.map(l=>l.k)
}

export function Trend(){
  const series=useSyncExternalStore(subscribeMeter,readings)
  const id=useId().replace(/[^a-z0-9]/gi,'')
  const [hover,setHover]=useState<number|null>(null)
  const [selected,select]=useState(selectedTraces)
  function toggle(key:Trace){
    const next=selected.includes(key)?selected.filter(k=>k!==key):[...selected,key]
    select(next)
    try{localStorage.setItem(preference,JSON.stringify(next))}catch{/* Retain the in-memory choice. */}
  }
  const last=Math.max(...lines.map(({k})=>series[k].at(-1)?.at??0))
  const traces=useMemo(()=>lines.filter(l=>selected.includes(l.k)).map(line=>{
    const points=series[line.k].filter(p=>last-p.at<=60000).map(p=>({
      ...p,x:1000-(last-p.at)/60,y:160-pct(p.value)*1.6
    }))
    const path=points.map((p,i)=>{
      if(p.value<0)return ''
      return (connected(points[i-1],p)?'L':'M')+p.x+' '+p.y
    }).join(' ').trim()
    const tail=points.at(-1)
    return {...line,points,path,tail:tail && tail.value>=0?tail:null}
  }),[series,last,selected])
  const focus=hover===null?null:last-(1000-hover)*60
  return <section className="panel trend"><div className="panel-title"><h2>实时趋势</h2><span className="subtle" title="收起到托盘后约每 6 秒采样，恢复时补回实际读数。">近 60 秒</span>
    <div className="legend push" role="group" aria-label="选择趋势曲线">{lines.map(l=>
      <label key={l.k} title={l.hint}>
        <input type="checkbox" data-toggle={l.k} style={{accentColor:l.color}} checked={selected.includes(l.k)} onChange={()=>toggle(l.k)}/>
        <span>{l.label}</span>
      </label>
    )}</div></div>
    <div className="plot" onPointerLeave={()=>setHover(null)} onPointerMove={e=>{const r=e.currentTarget.getBoundingClientRect();setHover((e.clientX-r.left)*1000/r.width)}}>
      {[100,75,50,25,0].map(n=><div className="gridline" style={{top:100-n+'%'}} key={n}><span>{n}%</span></div>)}
      <svg viewBox="0 -3 1000 166" preserveAspectRatio="none" aria-label={traces.map(l=>l.label).join('、')+'趋势'} role="img">
        {traces.map(({k,color,path,points,tail})=>
          <g key={k} data-trace={k}>
            {k==='windows' && tail && !path.slice(1).includes('M')&&<>
              <defs><linearGradient id={id} x1="0" y1="0" x2="0" y2="1"><stop stopColor={color} stopOpacity=".16"/><stop offset="1" stopColor={color} stopOpacity=".01"/></linearGradient></defs>
              <path d={path+' L'+tail.x+' 160 L'+points.find(p=>p.value>=0)!.x+' 160Z'} fill={'url(#'+id+')'}/>
            </>}
            <path d={path} fill="none" vectorEffect="non-scaling-stroke" strokeLinecap="round" strokeWidth="2" strokeLinejoin="round" stroke={color} strokeDasharray={k==='busy'?'6 4':undefined}/>
            {tail&&<circle cx={tail.x} cy={tail.y} r="3.6" fill={color}/>}
          </g>)}
      </svg>
      {!traces.length?<div className="trend-empty">勾选上方指标查看曲线</div>:hover!==null && focus!==null && last>0 && <div className="crosshair" style={{left:hover/10+'%'}}><div className={'tooltip '+(hover>650?'flip':'')}>
        {new Date(focus).toLocaleTimeString('zh-CN',{hour12:false})}
        {traces.map(({k,label,points})=>{
          const p=points.reduce<typeof points[number]|undefined>((best,v)=>!best||Math.abs(v.at-focus)<Math.abs(best.at-focus)?v:best,undefined)
          return <div key={k}>{label}　{!p||p.value<0||Math.abs(p.at-focus)>maxGap(p)/2?'—':Math.round(p.value)+'%'}</div>
        })}</div></div>}
      <div className="axis">{[60,45,30,15,0].map(t=><span key={t}>{t?t+' 秒前':'现在'}</span>)}</div>
    </div>
  </section>
}
