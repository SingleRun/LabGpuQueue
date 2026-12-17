import {createContext,useContext,type MouseEvent} from 'react'
import {windowCommand} from './bridge'

export const FrameState=createContext({maximized:false,nativeDrag:true})

// Current WebView2 handles the draggable regions itself, including double click and the system menu.
export function dragFallback({nativeDrag,maximized}:{nativeDrag:boolean;maximized:boolean}){
  if(nativeDrag)return
  return (e:MouseEvent)=>{
    if(e.button!==0 || (e.target as Element).closest('button,input,select,a'))return
    e.preventDefault()
    windowCommand(e.detail===2?(maximized?'restore':'maximize'):'drag')
  }
}

export function WindowButtons(){
  const {maximized}=useContext(FrameState)
  const zoom=maximized?'还原窗口':'最大化'
  return <div className="window-buttons" role="group" aria-label="窗口控制">
    <button type="button" data-window="minimize" title="最小化" aria-label="最小化" onClick={()=>windowCommand('minimize')}>
      <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M2.5 8.5h11"/></svg>
    </button>
    <button type="button" data-window={maximized?'restore':'maximize'} title={zoom} aria-label={zoom}
      onClick={()=>windowCommand(maximized?'restore':'maximize')}>
      <svg viewBox="0 0 16 16" aria-hidden="true">{maximized?
        <><path d="M5.5 4V2.5h8v8H12"/><rect x="2.5" y="5.5" width="8" height="8" rx="1"/></>:
        <rect x="3" y="3" width="10" height="10" rx="1.3"/>}</svg>
    </button>
    <button type="button" data-window="close" title="收起到系统托盘，继续后台运行" aria-label="收起到系统托盘" onClick={()=>windowCommand('close')}>
      <svg viewBox="0 0 16 16" aria-hidden="true"><path d="m3 3 10 10M13 3 3 13"/></svg>
    </button>
  </div>
}

export function WindowStrip(){
  const fallback=dragFallback(useContext(FrameState))
  return <div className="window-strip" onMouseDown={fallback}><WindowButtons/></div>
}
