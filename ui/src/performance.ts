// Desktop RTX 4090, at the public 2.52 GHz boost clock. Decimal bytes and FLOPs.
export const fp32Peak=82.6
export const bandwidthPeak=1008
export const is4090=(name:string)=>/^(?:NVIDIA )?(?:GeForce )?RTX 4090$/i.test(name.trim())
const positive=(n:number)=>Number.isFinite(n)&&n>0
export function efficiency(tflops:number,peak:number,gbps?:number){
  if(!positive(tflops)||!positive(peak)||gbps!==undefined&&!positive(gbps))return null
  const compute=100*tflops/peak
  if(!positive(compute))return null
  if(gbps===undefined)return {compute}
  const intensity=1000*tflops/gbps
  const memoryBound=intensity*bandwidthPeak/1000
  const ceiling=Math.min(peak,memoryBound)
  const roof=100*tflops/ceiling
  if(![intensity,memoryBound,roof].every(positive))return null
  return {compute,intensity,ceiling,roof,memoryBound:memoryBound<peak}
}

// Work and DRAM traffic must describe the same steps and the same elapsed time.
export function estimate(gflopsPerStep:number,steps:number,seconds:number,peak:number,gbPerStep?:number){
  if(![gflopsPerStep,steps,seconds,peak].every(positive)||!Number.isSafeInteger(steps))return null
  const tflops=gflopsPerStep*steps/seconds/1000
  const gbps=gbPerStep===undefined?undefined:gbPerStep*steps/seconds
  const result=efficiency(tflops,peak,gbps)
  return result?{...result,tflops,gbps}:null
}

export const metrics={
  ns:'gpu__time_duration.sum',sm:'sm__cycles_active.avg.pct_of_peak_sustained_elapsed',
  tensor:'sm__pipe_tensor_cycles_active.avg.pct_of_peak_sustained_elapsed',
  read:'dram__bytes_read.sum',write:'dram__bytes_write.sum',
  add:'smsp__sass_thread_inst_executed_op_fadd_pred_on.sum',
  mul:'smsp__sass_thread_inst_executed_op_fmul_pred_on.sum',
  fma:'smsp__sass_thread_inst_executed_op_ffma_pred_on.sum'
}
export const exampleCommand='ncu.bat --clock-control none --cache-control none --launch-count 20 --csv --page raw --print-units base --metrics '+Object.values(metrics).join(',')+' --log-file kernels.csv python train.py'

export type Kernel={
  id:number;name:string;device:string;ns:number;sm?:number;tensor?:number;read?:number;write?:number;gbps?:number;fp32?:number
}
export type Profile={kernels:Kernel[];count:number;skipped:number}
export const maxReportBytes=8*1024*1024
const formatError=()=>new Error('请导入 Nsight Compute 的原始 CSV，使用 --csv --page raw --print-units base。')

// Nsight quotes kernel signatures and groups thousands, e.g. "1,234.56".
function fields(line:string){
  const row:string[]=[]
  let value='',quoted=false
  for(let i=0;i<line.length;i++){
    const c=line[i]
    if(c==='"'){
      if(quoted&&line[i+1]==='"'){value+='"';i++}
      else quoted=!quoted
    }else if(c===','&&!quoted){
      if(row.length>=8192)throw formatError()
      row.push(value.trim());value=''
    }else value+=c
  }
  if(quoted)throw formatError()
  row.push(value.trim())
  return row
}

export function parseProfile(csv:string):Profile{
  if(csv.length>maxReportBytes||csv.includes('\0'))throw formatError()
  if(/ERR_NVGPUCTRPERM|CUPTI_ERROR_INSUFFICIENT_PRIVILEGES/.test(csv)&&!csv.includes(metrics.ns))
    throw new Error('NVIDIA 拒绝访问性能计数器。请联系管理员核对采集权限。整卡导出和按工作量估算仍可使用。')
  const lines=csv.replace(/^\uFEFF/,'').split(/\r?\n/)
  const index=lines.findIndex(line=>/^"?ID"?,/.test(line)&&line.includes('Kernel Name')&&line.includes(metrics.ns))
  if(index<0||index+2>=lines.length)throw formatError()
  const headers=fields(lines[index]),units=fields(lines[index+1])
  const columns=new Map(headers.map((h,i)=>[h,i]))
  const column=(key:string)=>columns.get(key)??-1
  const unit=(key:string)=>units[column(key)]
  if(!['nsecond','ns'].includes(unit(metrics.ns)))throw formatError()
  const kernels:Kernel[]=[]
  let skipped=0
  for(let i=index+2;i<lines.length;i++){
    const line=lines[i].trim()
    if(!line||line.startsWith('=='))continue
    if(kernels.length+skipped>=10000)throw new Error('单次最多分析 10,000 个内核，请缩小采集范围。')
    const row=fields(line)
    const rawID=row[column('ID')]??''
    const id=Number(rawID.replaceAll(',',''))
    if(row.length!==headers.length||!/^\d+(?:,\d{3})*$/.test(rawID)||id>2147483647){skipped++;continue}
    const get=(key:string,expected:string)=>{
      const raw=row[column(key)]
      if(!raw||unit(key)!==expected||!/^(?:\d+|\d{1,3}(?:,\d{3})+)(?:\.\d+)?(?:e[+-]?\d+)?$/i.test(raw))return
      const n=Number(raw.replaceAll(',',''))
      return Number.isFinite(n)&&n>=0&&n<1e30?n:undefined
    }
    const ns=get(metrics.ns,unit(metrics.ns))
    if(!ns){skipped++;continue}
    const rate=(key:string)=>{
      const bytes=get(key,'byte'),perSec=get(key+'.per_second','byte/second')
      return bytes!==undefined?bytes/ns:perSec===undefined?undefined:perSec/1e9
    }
    const read=rate(metrics.read),write=rate(metrics.write)
    const gbps=read!==undefined&&write!==undefined?read+write:rate('dram__bytes.sum')
    const add=get(metrics.add,'inst'),mul=get(metrics.mul,'inst'),fma=get(metrics.fma,'inst')
    const fp32=add!==undefined&&mul!==undefined&&fma!==undefined?(add+mul+2*fma)/(ns*1000):undefined
    // Default Nsight sections sometimes give the cycle counts instead of SM Active.
    const active=get('sm__cycles_active.avg','cycle')
    const hz=get('sm__cycles_elapsed.avg.per_second','cycle/second')
    const elapsed=get('sm__cycles_elapsed.avg','cycle')??(hz===undefined?undefined:hz*ns/1e9)
    const ratio=active!=null&&elapsed&&active<=elapsed?100*active/elapsed:undefined
    const percent=(key:string)=>{const v=get(key,'%');return v!=null&&v<=100?v:undefined}
    const sm=percent(metrics.sm)??ratio,tensor=percent(metrics.tensor)
    if(sm===undefined&&gbps===undefined&&fp32===undefined&&tensor===undefined){skipped++;continue}
    kernels.push({id,name:row[column('Kernel Name')]?.slice(0,512)||'未命名内核',
      device:row[column('device__attribute_display_name')]?.slice(0,128)||'',ns,read,write,gbps,fp32,sm,tensor})
  }
  if(!kernels.length)throw new Error('报告中没有可分析的内核。请检查采集权限、指标名称和计量单位。')
  kernels.sort((a,b)=>b.ns-a.ns)
  return {kernels:kernels.slice(0,50),count:kernels.length,skipped}
}
