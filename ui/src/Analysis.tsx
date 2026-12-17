import {useRef,useState} from 'react'
import {ChevronDown,Download,FileChartColumn,Info,Upload,X} from 'lucide-react'
import {call} from './bridge'
import {driverUtilization,type Gpu} from './model'
import {bandwidthPeak,estimate,exampleCommand,fp32Peak,is4090,maxReportBytes,parseProfile,type Profile} from './performance'

type Props={visible:boolean;gpu:Gpu|null;notify:(m:{text:string;alert?:boolean})=>void}
const format=(n?:number|null,unit='',digits=1)=>{
  if(n==null||!Number.isFinite(n))return '—'
  const text=n===0?'0':n<10**(-digits)||n>=1e6?n.toExponential(2):String(Number(n.toFixed(digits)))
  return text+unit
}
const peaks=[
  ['FP32 · CUDA 核心',fp32Peak],
  ['TF32 · Tensor Core',82.6],
  ['FP16 / BF16 · FP32 累加',165.2],
  ['FP16 · FP16 累加',330.3]
] as const
const initial={work:'',steps:'',seconds:'',traffic:''}
const inputs=[
  ['work','每步计算量','GFLOP'],['steps','计时步数','步'],['seconds','总耗时','秒'],['traffic','每步显存读写量','GB，可选']
] as const

function Value({label,value,unit,metric,hint}:{label:string;value:string;unit?:string;metric?:string;hint?:string}){
  return <div data-metric={metric} title={hint}><span>{label}</span><strong>{value}{value!=='—'&&unit&&<small>{unit}</small>}</strong></div>
}

function KernelReport({report}:{report:Profile}){
  const [index,select]=useState(0)
  const k=report.kernels[index]
  const comparable=is4090(k.device)
  const bandwidth=comparable&&k.gbps!=null?k.gbps/bandwidthPeak*100:undefined
  const scalar=comparable&&k.fp32!=null?k.fp32/fp32Peak*100:undefined
  return <>
    <div className="kernel-chooser">
      <label className="select"><select aria-label="按耗时选择内核" value={index} onChange={e=>select(+e.target.value)} title={k.name}>
        {report.kernels.map((row,i)=><option key={i} value={i}>#{row.id}　{format(row.ns/1000,' μs',2)}　{row.name}</option>)}
      </select><ChevronDown size={15}/></label>
      <span className="muted">{report.count} 次调用{report.count>50?' · 显示最慢 50 次':''}{report.skipped?' · 跳过 '+report.skipped+' 行':''}</span>
    </div>
    <div className="perf-values kernel-results">
      <Value label="SM 活跃度" value={format(k.sm)} unit="%"/>
      <Value label="显存读写带宽" value={format(k.gbps)} unit="GB/s"/>
      <Value label="Tensor 管线活跃度" value={format(k.tensor)} unit="%"/>
      <Value label="标量 FP32 吞吐" value={format(k.fp32,'',2)} unit="TFLOPS"/>
    </div>
    <div className="analysis-note">
      <strong>{k.device||'报告未提供显卡型号'}</strong> · 读取 {format(k.read,' GB/s')}，写入 {format(k.write,' GB/s')}
      {bandwidth!=null&&<>，占标称总带宽 {format(bandwidth,'%')}</>}
      {scalar!=null&&<>。标量 FP32 达到参考峰值的 {format(scalar,'%')}</>}。
      <p>每次调用单独计算。FP32 仅统计加、乘和融合乘加，未计入 Tensor Core 运算。缺少的计数器显示为「—」。</p>
    </div>
  </>
}

function CaptureHelp(){
  return <details className="perf-help">
    <summary>如何采集自己的 CUDA 内核？</summary>
    <p>轮到你的任务后，在实验目录中用 Nsight Compute 启动自己的程序。替换下方的 python train.py，选择新的 CSV 文件名，避免覆盖旧报告。</p>
    <code>{exampleCommand}</code>
    <p>示例采集前 20 次调用。建议用 --launch-skip 跳过预热。分析可能重放内核、拖慢实验，需要有 GPU 性能计数器权限。仅导入原始 CSV，文件上限 8 MiB。</p>
    <p>若出现 ERR_NVGPUCTRPERM 或 CUPTI_ERROR_INSUFFICIENT_PRIVILEGES，请联系管理员核对 NVIDIA 的 GPU 性能计数器权限。导入已有报告、导出整卡数据和按工作量估算无需此权限。</p>
    <p>SM 是流式多处理器。SM 上至少有一个线程束处于活动状态的周期占比就是 SM 活跃度，等待数据的周期也可能计入。显存带宽按 DRAM 读取和写入字节之和除以内核耗时计算。</p>
  </details>
}

export function Performance({visible,gpu,notify}:Props){
  const [minutes,setMinutes]=useState(5)
  const [saving,save]=useState(false)
  const [manual,setManual]=useState(false)
  const [precision,choose]=useState(0)
  const [values,change]=useState(initial)
  const [report,setReport]=useState<Profile>()
  const [fileName,setFileName]=useState('')
  const [issue,setIssue]=useState('')
  const [opening,open]=useState(false)
  const file=useRef<HTMLInputElement>(null)
  if(!visible)return null
  const g=gpu?.error?null:gpu
  const limits=[g?.powerLimited?'功率限制':'',g?.thermalLimited?'温度限制':''].filter(Boolean)
  const limitText=limits.join(' · ')||(g?.powerLimited===false&&g.thermalLimited===false?'未触发功率或温度限制':'限制状态未知')
  async function exportData(kernels=false){
    save(true)
    try{
      const result=kernels?await call('exportKernels',{kernels:report?.kernels}):await call('exportGpu',{minutes})
      if(result.message)notify({text:result.message})
    }catch(e){notify({text:(e as Error).message,alert:true})}
    finally{save(false)}
  }
  async function loadReport(source:File){
    open(true);setIssue('');setReport(undefined);setFileName('')
    try{
      if(source.size>maxReportBytes)throw new Error('文件大于 8 MiB，请减少采集的内核或指标数量。')
      const data=parseProfile(await source.text())
      setReport(data);setFileName(source.name)
    }catch(e){setIssue((e as Error).message)}
    finally{open(false)}
  }
  const peak=peaks[precision][1]
  const result=estimate(+values.work,+values.steps,+values.seconds,peak,values.traffic===''?undefined:+values.traffic)
  const over=result&&(result.compute>100||(result.roof??0)>100)
  return <div className="performance numeric">
    <section className="panel perf-monitor">
      <div className="panel-title">
        <h2>整卡监测</h2>
        <span className="subtle truncate">{g?.name||'等待设备'}</span>
        <label className="select push"><select aria-label="导出时段" value={minutes} onChange={e=>setMinutes(+e.target.value)}>
          {[1,5,15,60].map(m=><option key={m} value={m}>近 {m} 分钟</option>)}
        </select><ChevronDown size={15}/></label>
        <button className="btn primary" data-action="export-gpu" disabled={saving} onClick={()=>exportData()}><Download/>导出 CSV</button>
      </div>
      {gpu?.error&&<p className="form-error">{gpu.error}</p>}
      <div className="perf-values">
        <Value label="NVIDIA 利用率" metric="nvidia" value={format(driverUtilization(g))} unit="%"
          hint="nvidia-smi 的 GPU-Util，表示驱动采样期间有 GPU 内核运行的时间占比。"/>
        <Value label="显存读写忙碌率" value={format(g?.memoryBusyPercent)} unit="%"/>
        <Value label="SM 频率" value={format(g?.smClockMHz)} unit="MHz"/>
        <Value label="显存频率" value={format(g?.memoryClockMHz)} unit="MHz"/>
        <Value label="功耗 / 当前上限" value={g?.powerWatts==null&&g?.powerLimitWatts==null?'—':format(g?.powerWatts)+' / '+format(g?.powerLimitWatts)} unit="W"/>
      </div>
      <div className="perf-foot"><span className={limits.length?'limited':''}>{g?.performanceState&&g.performanceState+' · '}{limitText}</span>
        <span>导出本次打开看板以来的整卡样本，最多保留 1 小时</span></div>
    </section>
    <section className="panel analysis">
      <div className="panel-title">
        <h2>算力分析</h2>
        <div className="segments push">{['内核实测','按工作量估算'].map((title,i)=>
          <button key={title} aria-pressed={manual===!!i} onClick={()=>setManual(!!i)}>{title}</button>)}</div>
      </div>
      {!manual?<div className="analysis-body">
        <input type="file" ref={file} hidden accept=".csv" aria-label="Nsight Compute 原始 CSV" onChange={e=>{
          const f=e.target.files?.[0];e.target.value='';if(f)void loadReport(f)
        }}/>
        <div className={'report-load'+(report?' loaded':'')}>
          <div className="report-icon"><FileChartColumn/></div>
          <div><b className="truncate">{report?fileName:'从 Nsight Compute 读取硬件计数器'}</b>
            <p>{report?'已按单次调用耗时从长到短排序':'查看 SM 活跃度、实际显存带宽和 FP32 吞吐。报告仅在本机解析。'}</p></div>
          <button className="btn push" data-action="import-ncu" disabled={opening} onClick={()=>file.current?.click()}><Upload/>{opening?'正在读取':report?'更换报告':'导入报告'}</button>
          {report&&<button className="btn" data-action="export-kernels" title={'导出当前列表中的 '+report.kernels.length+' 次内核调用'} disabled={saving} onClick={()=>exportData(true)}><Download/>导出分析</button>}
          {report&&<button className="icon" aria-label="清除报告" onClick={()=>{setReport(undefined);setFileName('')}}><X/></button>}
        </div>
        {issue&&<p className="form-error" role="alert">{issue}</p>}
        {report&&<KernelReport report={report}/>}
        <CaptureHelp/>
      </div>:<div className="analysis-body">
        <div className="peak-picker"><b>RTX 4090</b>
          <label className="select"><select aria-label="计算精度" value={precision} onChange={e=>choose(+e.target.value)}>
            {peaks.map(([title],i)=><option key={title} value={i}>{title}</option>)}
          </select><ChevronDown size={15}/></label>
          <span className="muted">稠密峰值 {peak} TFLOPS · 带宽 {bandwidthPeak} GB/s</span>
        </div>
        <div className="work-inputs">{inputs.map(([key,label,unit])=>
          <label key={key} className="field">{label}<input name={key} type="number" min="0" step={key==='steps'?1:'any'} value={values[key]}
            onChange={e=>change({...values,[key]:e.target.value})}/><span>{unit}</span></label>)}</div>
        <div className="perf-values calc-results" aria-live="polite">
          <Value label="有效算力" value={format(result?.tflops,'',2)} unit="TFLOPS"/>
          <Value label="算力峰值占比" value={format(result?.compute)} unit="%"/>
          <Value label="平均显存带宽" value={format(result?.gbps)} unit="GB/s"/>
          <Value label="Roofline 效率" value={format(result?.roof)} unit="%"/>
        </div>
        <div className="analysis-note">
          {over?<p className="limited">结果超过标称参考值，请核对运算精度、计时同步、工作量和 DRAM 流量。实际 Boost 频率也可能高于标称值。</p>:
            result?.roof!=null?<p>计算强度 {format(result.intensity,' FLOP/B')}，模型上限 {format(result.ceiling,' TFLOPS')}。{result.memoryBound?'上限取决于显存带宽，可检查中间张量读写和算子融合。':'上限取决于计算峰值，可检查算子并行度和所用精度。'}</p>:
            <p>有效算力（TFLOPS）= 每步 GFLOP × 步数 ÷ 总秒数 ÷ 1000。填入每步 DRAM 读写量后，可计算 Roofline 效率。</p>}
          <p>请排除预热，计时前后同步 GPU。每步计入完整批次，融合乘加按两次运算计。显存容量和读写忙碌率都不能代替读写量。</p>
        </div>
      </div>}
    </section>
    <div className="footnote"><Info/>整卡采样包含其他用户的负载。显存读写忙碌率表示读写所占的时间，无法直接换算成 GB/s。</div>
  </div>
}
