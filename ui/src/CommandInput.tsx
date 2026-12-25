import {useEffect,useLayoutEffect,useRef,useState,type KeyboardEvent} from 'react'
import {ArrowDown,ArrowUp,Trash2} from 'lucide-react'
import {call} from './bridge'

// Keep the draft and cursor with the submit dialog, even while another
// launch mode or the mail settings temporarily replace the command field.
export function useCommandHistory(enabled:boolean,initial:string,onChange?:(line:string)=>void){
  const [command,setCommand]=useState(initial)
  function change(line:string){setCommand(line);onChange?.(line)}
  const draft=useRef('')
  const [lines,setLines]=useState<string[]|null>(null)
  const [position,select]=useState(-1)
  const [error,fail]=useState(false)
  const [clearing,lock]=useState(false)
  useEffect(()=>{
    if(!enabled||lines!==null)return
    let active=true
    call('command-history').then(r=>{if(active)setLines(r.commandHistory||[])})
      .catch(()=>{if(active){fail(true);setLines([])}})
    return ()=>{active=false}
  },[enabled,lines])
  function move(step:1|-1){
    const next=position+step
    if(!lines||clearing||next< -1||next>=lines.length)return false
    if(position===-1)draft.current=command
    select(next)
    change(next===-1?draft.current:lines[next])
    return true
  }
  async function clear(){
    lock(true)
    try{
      const response=await call('clear-command-history')
      setLines(response.commandHistory||[])
      select(-1)
      draft.current=''
      fail(false)
    }catch{fail(true)}
    finally{lock(false)}
  }
  return {command,change,position,count:lines?.length??0,move,error,clearing,clear}
}

type Props={history:ReturnType<typeof useCommandHistory>;busy:boolean}
export function CommandInput({history,busy}:Props){
  const {command,change,position,count,error,clearing}=history
  const field=useRef<HTMLInputElement>(null)
  const [confirm,ask]=useState(false)
  const browsing=position>=0
  // A recalled line may be identical to the draft. Move the caret only on
  // navigation so edits, text selections and normal queue refreshes stay intact.
  const moved=useRef(false)
  useLayoutEffect(()=>{
    const input=field.current
    if(!moved.current||!input)return
    moved.current=false
    input.focus()
    input.setSelectionRange(input.value.length,input.value.length)
    input.scrollLeft=input.scrollWidth
  },[position])
  function move(step:1|-1){
    if(!busy&&history.move(step))moved.current=true
  }
  function onKey(event:KeyboardEvent<HTMLInputElement>){
    if(event.nativeEvent.isComposing||event.keyCode===229||event.altKey||event.ctrlKey||event.metaKey||event.shiftKey)return
    if(event.key!=='ArrowUp'&&event.key!=='ArrowDown')return
    if(!count||busy||clearing)return
    event.preventDefault()
    ask(false)
    move(event.key==='ArrowUp'?1:-1)
  }
  async function clear(){
    await history.clear()
    ask(false)
    field.current?.focus()
  }
  return <div className="field command-field">
    <div className="command-heading">
      <label htmlFor="experiment-command">实验命令</label>
      <div className="command-history" role="group" aria-label="本账号的命令历史">
        {confirm?<><span>清空本机命令历史？</span>
          <button type="button" disabled={clearing} onClick={()=>ask(false)}>取消</button>
          <button type="button" disabled={clearing} className="erase" onClick={clear}>确认清空</button></>:<>
          <span id="history-hint" aria-live="polite" title="在命令框按 ↑ 查看上一条，按 ↓ 返回下一条或当前草稿。只填入命令，不会提交。">
            {error?'命令历史不可用':browsing?'命令历史 '+(position+1)+' / '+count:count?'命令历史':'暂无命令历史'}
          </span>
          <button type="button" aria-label="上一条命令" title="上一条命令（↑）" disabled={busy||clearing||position+1>=count} onClick={()=>move(1)}><ArrowUp size={15}/></button>
          <button type="button" aria-label="下一条命令" title={position===0?'返回当前草稿（↓）':'下一条命令（↓）'} disabled={busy||clearing||!browsing} onClick={()=>move(-1)}><ArrowDown size={15}/></button>
          {(!!count||error)&&<button type="button" className="erase" title="清空本账号在本机的命令历史，保留当前输入和实验任务" aria-label="清空命令历史" disabled={busy||clearing} onClick={()=>ask(true)}><Trash2 size={13}/></button>}
        </>}
      </div>
    </div>
    <input id="experiment-command" name="command" ref={field} className="mono" required maxLength={32000}
      value={command} onChange={e=>change(e.target.value)} onKeyDown={onKey} aria-keyshortcuts="ArrowUp ArrowDown"
      spellCheck={false} autoComplete="off" placeholder={'D:\\Anaconda3\\python.exe train.py --epochs 20'}/>
  </div>
}
