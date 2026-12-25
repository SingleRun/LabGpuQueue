import {useState} from 'react'
import {Bot,ChevronDown,Copy,MessageSquareText,ShieldCheck,Wrench} from 'lucide-react'
import {call} from './bridge'
import {formats,modeNames,promptExamples,registration,toolGuide,verifyPrompt,type AgentMode,type Format} from './agent'

const instructions={
  cli:'如果已安装 Codex CLI，用自己的普通账号在本机 PowerShell 中运行一次下方命令。',
  toml:'将下方内容合并到你在这台服务器上的 Codex 配置文件 config.toml。已有同名服务时，更新原条目即可。',
  json:'适用于支持 mcpServers 的客户端。将下方条目合并到已有配置，保留其他服务。'
}
const introduction={
  service:'通过 MCP 让 Agent 帮你排队、等待和查日志。任务会同步到所有人的看板。',
  demo:'这是独立的体验队列。请保持 Demo.cmd 运行，仅用于 CPU 自检，邮件为模拟发送。',
  readonly:'当前只能查询本机 GPU 和计算进程。管理员安装共享服务后，请重新复制正式队列的配置。'
}
type GuideProps={
  mode:AgentMode;path?:string|null;user:string
  notify:(message:{text:string;alert?:boolean})=>void
}

export function AgentGuide({mode,path,user,notify}:GuideProps){
  const [format,choose]=useState<Format>('cli')
  const [index,select]=useState(0)
  const examples=promptExamples(mode)
  const list=toolGuide(mode)
  const verify=verifyPrompt(mode)
  const config=path?registration(path,mode,format):null
  async function copy(guideText:string,subject:string){
    try{
      await call('copy-guide',{guideText})
      notify({text:subject+'已复制'})
    }catch{notify({text:'复制失败，请选中文字后按 Ctrl+C。',alert:true})}
  }
  return <div className="agent-guide">
    <div className="agent-intro">
      <span className="agent-bot"><Bot size={25}/></span>
      <div><h2>用 Agent {mode==='readonly'?'查看 GPU 状态':'管理实验'}</h2><p>{introduction[mode]}</p></div>
      <span className="agent-mode">{modeNames[mode]}</span>
    </div>
    <section className="panel agent-setup">
      <div className="agent-step">
        <div className="agent-heading"><span>1</span><h2>配置 MCP</h2>
          <div className="segments push" role="group" aria-label="选择一种接入方式">
            {(Object.keys(formats) as Format[]).map(key=><button key={key} data-format={key}
              aria-pressed={format===key} onClick={()=>choose(key)}>{formats[key]}</button>)}
          </div>
        </div>
        {config?<><p>{instructions[format]}</p>
          <div className="agent-snippet">
            <pre data-guide="config">{config}</pre>
            <button className="btn primary" data-copy="config" onClick={()=>copy(config,format==='cli'?'命令':'配置')}><Copy/>{format==='cli'?'复制命令':'复制配置'}</button>
          </div></>:<p role="alert">找不到 gpuq.exe，请检查程序是否完整，再重新打开看板。</p>}
      </div>
      <div className="agent-step">
        <div className="agent-heading"><span>2</span><h2>验证连接</h2></div>
        <p>重新连接或重启 Agent，把这句话发给它。</p>
        <div className="agent-snippet">
          <span data-guide="verify">{verify}</span>
          <button className="btn" data-copy="verify" onClick={()=>copy(verify,'验证提示词')}><Copy/>复制提示词</button>
        </div>
        <p className="agent-check"><ShieldCheck size={16}/><span>核对返回值，<code>mode</code> 应为 <b>{mode}</b>，<code>user</code> 应为 <b>{user}</b>。{mode==='service'&&'请只向可信的 Agent 授权，命令会以你的账号运行。'}</span></p>
      </div>
    </section>
    <section className="panel agent-examples">
      <div className="agent-heading"><MessageSquareText/><h2>可以这样问 Agent</h2></div>
      <div className="agent-topics" role="group" aria-label="提示词示例">
        {examples.map(({label},i)=><button key={label} aria-pressed={index===i} onClick={()=>select(i)}>{label}</button>)}
      </div>
      <div className="agent-snippet">
        <span data-guide="example" aria-live="polite">{examples[index].text}</span>
        <button className="btn" data-copy="example" onClick={()=>copy(examples[index].text,'示例提示词')}><Copy/>复制示例</button>
      </div>
      {mode!=='readonly'&&<p>每个账号最多占一个公共排位或 GPU 名额，其余实验进入个人队列。个人队列默认最多 50 项，冻结任务会保留在个人顺序中。退出 Agent 后，排队和暂停倒计时仍会继续。</p>}
      <details className="agent-tools">
        <summary><Wrench size={16}/>MCP 工具速查 <span className="count">{list.length}</span><ChevronDown className="push"/></summary>
        <dl>{list.map(([name,desc])=><div key={name}><dt>{name}</dt><dd>{desc}</dd></div>)}</dl>
      </details>
    </section>
  </div>
}
