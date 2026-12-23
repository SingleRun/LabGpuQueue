import {useEffect,useRef,useState,type ReactNode} from 'react'
import {Check,Copy,FolderOpen,Terminal} from 'lucide-react'
import {call} from './bridge'

function CommandRow({icon,label,value}:{icon:ReactNode;label:string;value:string}){
  const text=useRef<HTMLElement>(null)
  const [feedback,show]=useState('')
  useEffect(()=>{
    if(!feedback)return
    const timer=window.setTimeout(()=>show(''),2200)
    return ()=>clearTimeout(timer)
  },[feedback])
  async function copy(){
    try{
      await navigator.clipboard.writeText(value)
      show('已复制')
    }catch{
      if(!text.current)return
      window.getSelection()?.selectAllChildren(text.current)
      show('按 Ctrl+C 复制')
    }
  }
  return <div>
    <dt>{icon}{label}</dt>
    <dd>
      <code ref={text}>{value.split(/(?<!\S)(--?[\w-]{1,48})(?=\s|=|$)/g).map((part,i)=>
        i%2?<span key={i}>{part}</span>:part)}</code>
      <button type="button" className="icon tiny" onClick={copy} aria-label={'复制'+label} title={'复制'+label}>
        {feedback==='已复制'?<Check size={15}/>:<Copy size={15}/>}
      </button>
      <span role="status">{feedback}</span>
    </dd>
  </div>
}

export function CommandDetails({id}:{id:string}){
  const [details,setDetails]=useState<{cwd:string;line:string}>()
  const [failed,fail]=useState(false)
  const [attempt,retry]=useState(0)
  useEffect(()=>{
    let live=true
    call('read-command',{id}).then(r=>{
      if(!live)return
      if(r.cwd&&r.commandLine)setDetails({cwd:r.cwd,line:r.commandLine})
      else fail(true)
    }).catch(()=>{if(live)fail(true)})
    return ()=>{live=false}
  },[id,attempt])
  if(!details)return <div className="command-details pending" role="status">
    {failed?<>暂时无法读取工作目录和实验命令。<button type="button" className="link" onClick={()=>{fail(false);retry(n=>n+1)}}>重试</button></>:'正在读取工作目录和实验命令…'}
  </div>
  return <dl className="command-details">
    <CommandRow icon={<FolderOpen size={16}/>} label="工作目录" value={details.cwd}/>
    <CommandRow icon={<Terminal size={16}/>} label="实验命令" value={details.line}/>
  </dl>
}
