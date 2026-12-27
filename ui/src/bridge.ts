import type { Packet,Response } from './model'

type NativeView = {
  postMessage(data:unknown):void
  addEventListener(event:'message',cb:(e:MessageEvent<Packet>)=>void):void
  removeEventListener(event:'message',cb:(e:MessageEvent<Packet>)=>void):void
}
const web=(window as unknown as {chrome?:{webview?:NativeView}}).chrome?.webview
let sequence=0
const requests=new Map<number,(data:Response)=>void>()
export const view=(kind:'usage'|'history'|'performance'|'updates'|'releases'|'agent'|'other',year:number)=>web?.postMessage({op:'view',kind,year})
export const markRelease=(kind:'seen'|'hidden',id:string)=>web?.postMessage({op:'release-mark',kind,id})
export const restored=()=>web?.postMessage({op:'restored'})
export const windowCommand=(kind:'minimize'|'maximize'|'restore'|'close'|'drag')=>web?.postMessage({op:'window',kind})
export const frameColors=(dark:boolean,sidebar:number)=>web?.postMessage({op:'frame',kind:dark?'dark':'light',sidebar})
export const refresh=()=>web?.postMessage({op:'refresh'})
export function connect(onPacket:(packet:Exclude<Packet,{type:'reply'}>)=>void){
  if(!web) throw new Error('请从实验室GPU排队桌面程序打开此页面。')
  const receive=({data}:MessageEvent<Packet>)=>{
    if(data.type==='reply')requests.get(data.seq)?.(data.data)
    else onPacket(data)
  }
  web.addEventListener('message',receive)
  web.postMessage({op:'init'})
  return ()=>{
    web.removeEventListener('message',receive)
    for(const finish of requests.values())finish({ok:false,message:'窗口已关闭。'})
    requests.clear()
  }
}
export function call(op:string,params:object={}):Promise<Response>{
  return new Promise((resolve,reject)=>{
    const seq=++sequence
    const timer=window.setTimeout(()=>{
      requests.delete(seq)
      reject(new Error('操作超时，请刷新后核对状态。'))
    },['browse','exportGpu','exportKernels','update-choose'].includes(op)?600000:30000)
    requests.set(seq,data=>{
      requests.delete(seq)
      clearTimeout(timer)
      if(data.ok)resolve(data)
      else reject(Object.assign(new Error(data.message||'操作失败，请刷新后重试。'),{code:data.code}))
    })
    try {
      if(!web)throw new Error('桌面连接不可用。')
      web.postMessage({...params,seq,op})
    }catch(e){clearTimeout(timer);requests.delete(seq);reject(e)}
  })
}
