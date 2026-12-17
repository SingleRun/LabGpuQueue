import {test} from 'node:test'
import assert from 'node:assert/strict'
import {estimate,efficiency,metrics,parseProfile,fp32Peak,is4090} from '../src/performance.ts'

test('FP32 estimate uses GFLOP per step, measured seconds and decimal TFLOPS',()=>{
  const value=estimate(826,100,2,fp32Peak)
  assert.equal(value.tflops,41.3)
  assert.equal(value.compute,50)
  assert.equal(value.roof,undefined)
  assert.equal(value.gbps,undefined)
})
test('Roofline uses the lower of the precision and DRAM bounds',()=>{
  const a=estimate(10,100,1,82.6,5.04)
  assert.equal(a.tflops,1)
  assert.equal(a.gbps,504)
  assert.equal(a.memoryBound,true)
  assert.ok(Math.abs(a.roof-50)<1e-8)
  const b=estimate(826,100,2,165.2,1)
  assert.equal(b.memoryBound,false)
  assert.equal(b.roof,25)
  assert.equal(b.compute,25)
})
test('no guessed efficiency for unknown or inconsistent workloads',()=>{
  for(const args of [[1,0,1,1],[1,2.5,1,1],[1,2,0,1],[1,2,3,4,-5],[1,2,3,4,0],[1,1,1,NaN],[Infinity,1,1,1]])
    assert.equal(estimate(...args),null)
  assert.equal(efficiency(110,100).compute,110)
  assert.equal(efficiency(1e308,1e-309),null)
})
const head=['ID','Kernel Name','device__attribute_display_name',...Object.values(metrics)]
const units=['','','','nsecond','%','%','byte','byte','inst','inst','inst']
const line=row=>row.map(v=>'"'+String(v).replaceAll('"','""')+'"').join(',')
const data=['0','op("f", int)','NVIDIA GeForce RTX 4090','1,000.00','83.25','0','30,000','20,000','500,000','500,000','1,000,000']
const csv=(...rows)=>'\uFEFF==PROF== Profiling\r\n'+[head,units,...rows].map(line).join('\r\n')+'\r\n'
test('NCU base units, embedded commas, quoted signatures, FMA=2 and sorted calls',()=>{
  const result=parseProfile(csv(data,['1','slow','RTX 4090','2,000',...data.slice(4)]))
  const [slow,fast]=result.kernels
  assert.equal(result.count,2)
  assert.equal(fast.name,data[1])
  assert.equal(fast.sm,83.25)
  assert.equal(fast.tensor,0)
  assert.equal(fast.gbps,50)
  assert.equal(fast.fp32,3)
  assert.equal(slow.read,15)
  assert.equal(slow.write,10)
  assert.equal(slow.fp32,1.5)
  assert.ok(is4090(fast.device)&&!is4090('NVIDIA GeForce RTX 4090 Laptop GPU')&&!is4090('NVIDIA RTX A2000'))
})
test('missing and unrelated counters never become zero',()=>{
  const altered=[...data]
  altered[4]='n/a';altered[5]='-1';altered[8]=''
  const result=parseProfile(csv(altered,['2','bad']))
  const [k]=result.kernels
  assert.equal(k.sm,undefined);assert.equal(k.fp32,undefined);assert.equal(k.tensor,undefined)
  assert.equal(k.gbps,50);assert.equal(result.skipped,1)
})
test('reject invalid uploads, unrecognized units and ambiguous locale',()=>{
  for(const raw of ['','invalid',csv(data).replace('nsecond','usecond'),csv(data).replace('1,000.00','1.000,00'),
    csv(data).replace('"0","op','"0","bad"op'),csv(data).replace('1,000.00','0')])
    assert.throws(()=>parseProfile(raw))
})
test('default NCU reports can expose elapsed cycle rate and device bandwidth without explicit SM percentage',()=>{
  const input=[['ID','Kernel Name',metrics.ns,'sm__cycles_active.avg','sm__cycles_elapsed.avg.per_second','dram__bytes.sum.per_second'],
    ['','','nsecond','cycle','cycle/second','byte/second'],
    ['0','Kernel','1,000','825','1,000,000,000','204,358,280,894.36']].map(line).join('\n')
  const [k]=parseProfile(input).kernels
  assert.equal(k.sm,82.5)
  assert.equal(k.read,undefined)
  assert.ok(Math.abs(k.gbps-204.35828)<1e-4)
})
test('UI keeps only the 50 slowest launches after parsing',()=>{
  const many=Array.from({length:80},(_,i)=>[String(i),'kernel '+i,'RTX 4090',String(i+1),...data.slice(4)])
  const report=parseProfile(csv(...many))
  assert.equal(report.kernels.length,50)
  assert.equal(report.count,80)
  assert.equal(report.kernels.at(-1).ns,31)
})
test('NVIDIA permission errors are distinguished from malformed reports',()=>{
  for(const msg of ['==ERROR== ERR_NVGPUCTRPERM','CUPTI_ERROR_INSUFFICIENT_PRIVILEGES'])
    assert.throws(()=>parseProfile(msg),/计数器/)
})
