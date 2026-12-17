import {memPct,type Gpu,type Meter,type TrendPoint} from './model.ts'

type Sample={at:number;value:number;background?:boolean}
type WindowsSample=Sample & {live:boolean;seconds:number}
export type Series={uuid:string;windows:WindowsSample[];busy:Sample[];mem:Sample[]}
export const emptySeries:Series={uuid:'',windows:[],busy:[],mem:[]}
const percent=(v:number|null|undefined)=>v!=null && v>=0 && v<=100?v:-1

// The first background snapshot can arrive up to a foreground interval plus a tray interval later.
export function maxGap(p:Sample){
  return p.background?10500:'live' in p && p.live?2500:5500
}
export function connected(a:Sample|undefined,b:Sample){
  return !!a && a.value>=0 && b.value>=0 && b.at>a.at && b.at-a.at<=Math.max(maxGap(a),maxGap(b))
}

function append<T extends Sample>(points:T[],sample:T):T[] {
  const last=points.at(-1)
  if(last && sample.at<last.at)return points
  return [...points.filter(p=>sample.at-p.at<=60000 && p.at!==sample.at).slice(-60),sample]
}

// Keep only scalar telemetry. Slow snapshots must not overwrite a fresh one-second reading.
export function appendReading(old:Series,packet:Gpu|Meter|TrendPoint|null,background=false):Series {
  if(!packet)return emptySeries
  if('type' in packet){
    const at=Date.parse(packet.at)
    if(!old.uuid || old.uuid!==packet.uuid || !Number.isFinite(at) || percent(packet.load)<0)return old
    const windows=append(old.windows,{at,value:packet.load,live:true,seconds:1})
    return windows===old.windows?old:{...old,windows}
  }
  if('error' in packet && packet.error)return emptySeries
  const at=packet.sampledAt?Date.parse(packet.sampledAt):Date.now()
  if(!Number.isFinite(at))return old
  const series=old.uuid===packet.uuid?old:emptySeries
  const last=series.windows.at(-1)
  const engine='memoryPercent' in packet?packet.gpuUtilization:packet.utilizationSource==='windows'?packet.utilization:null
  const memory='memoryPercent' in packet?percent(packet.memoryPercent):memPct(packet)
  const time=background?{at,background:true}:{at}
  const windows=!background && last?.live && at-last.at<2400?series.windows:append(series.windows,{
    ...time,value:percent(engine),live:false,seconds:Math.max(1,Math.round(packet.utilizationSeconds??3))
  })
  return {uuid:packet.uuid,windows,
    busy:append(series.busy,{...time,value:percent(packet.memoryBusyPercent)}),
    mem:append(series.mem,{...time,value:memory})}
}

export function mergeReadings(old:Series,packet:Gpu|Meter|null,backfill?:TrendPoint[]|null){
  if(backfill==null || !packet || 'type' in packet)return appendReading(old,packet)
  // Only replay the current card, in sampling order, then bridge the short gap to the restore reading.
  let next=old
  for(const point of backfill)if(point.uuid===packet.uuid)next=appendReading(next,point,true)
  return appendReading(next,packet,true)
}

let series=emptySeries
const listeners=new Set<()=>void>()
export function updateReading(packet:Gpu|Meter|null,backfill?:TrendPoint[]|null) {
  const next=mergeReadings(series,packet,backfill)
  if(next===series)return
  series=next
  for(const notify of listeners)notify()
}
export function subscribeMeter(listener:()=>void) {
  listeners.add(listener)
  return ()=>{listeners.delete(listener)}
}
export const readings=()=>series
