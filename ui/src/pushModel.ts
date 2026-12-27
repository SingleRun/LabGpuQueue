export const eventNames={success:'实验成功',failure:'失败或中断',timeout:'运行超时',cancelled:'任务取消',released:'手动或自动释放',alert:'首次异常时额外提醒'}
export type EventKey=keyof typeof eventNames
export const keys=Object.keys(eventNames) as EventKey[]
export const templates:Record<EventKey,string>={
  success:'请查看本次实验的结果和日志，汇总关键指标，与已有基线对比，并给出下一步建议。缺少基线或结果文件时，请说明还需要哪些信息。',
  failure:'请先确认实验当前状态，查看失败项的日志和退出码，定位错误原因，给出修复建议。未经我确认，请不要修改代码、重跑实验或调整队列。',
  timeout:'请检查实验是否仍在运行，分析超时的原因和进度，给出下一步建议。未经我确认，请不要终止或恢复实验。',
  cancelled:'请记录已取消的实验，并检查是否有需要保留的中间结果。请勿自行重新提交。',
  released:'GPU 名额已释放，实验结果尚未确定。请核对输出文件和日志，说明能否确认实验结果。',
  alert:'这组实验首次出现异常。请核对异常项的状态和日志，给出排查建议，等待我的确认，不要自行重跑。'
}
export type AgentTarget={id:string;title:string;cwd?:string;updatedAt?:number;favorite:boolean;isDefault:boolean}
export type PushSpec={target:string;title?:string;wake:boolean;indexes?:number[]}&Partial<Record<EventKey,string|null>>
export type Member={id:string;name:string;status:string;result?:string;attempt?:number;exitCode?:number|null;runMs?:number}
export type Ticket={id:string;kind:string;state:string;createdAt:string;updatedAt:string;detail?:string;receipt?:string;nextAt?:string;tries:number}
export type Rule={id:string;revision:number;createdAt:string;closedAt?:string;paused:boolean;outcome?:string;push:PushSpec;members:Member[];events:Ticket[]}
export type Counts={waiting:number;pending:number;attention:number}
export const outcomes:Record<string,string>={...eventNames,unreadable:'配置损坏',test:'连接测试',cancelled_push:'推送已取消'}
export const deliveryNames:Record<string,string>={pending:'等待投递',sending:'正在投递',checking:'核对中',queued:'已排入会话',processing:'会话处理中',waking:'正在恢复会话',uncertain:'结果待核对',failed:'投递失败',wake_failed:'唤醒失败',delivered:'会话已收到',simulated:'模拟完成',cancelled:'已取消'}
export const retryable=(event:Ticket)=>['uncertain','failed','wake_failed'].includes(event.state)
export const uuid=(s:string)=>/^[\da-f]{8}-(?:[\da-f]{4}-){3}[\da-f]{12}$/i.test(s)&&!/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(s)
export function templateTab(key:string,shift:boolean,composing:boolean,value:string){
  return key==='Tab'&&!shift&&!composing&&!value
}
export function prepareSpec(spec:PushSpec,enabled:EventKey[],count:number){
  const used=enabled.filter(k=>k!=='alert'||count>1)
  if(!count||count>50)return {error:'请选择 1 至 50 个实验。'}
  if(!uuid(spec.target))return {error:'请选择目标会话。'}
  if(!used.some(k=>k!=='alert'))return {error:'请至少选择一种结果。'}
  const value:PushSpec={target:spec.target,title:spec.title?.trim(),wake:spec.wake}
  for(const k of used){
    const text=spec[k]?.trim()
    if(!text||text.length>2000)return {error:'请填写「'+eventNames[k]+'」的消息，也可以按 Tab 填入范本。'}
    value[k]=text
  }
  return {value}
}
// Track batch selection by stable keys even when a row is removed.
export function groupIndexes(rows:{key:number}[],ids:string[]){
  return rows.flatMap((r,i)=>ids.includes(String(r.key))?[i+1]:[])
}
