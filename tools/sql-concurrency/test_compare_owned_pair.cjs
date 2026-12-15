'use strict';
const {compare}=require('./compare_owned_pair.cjs');
const SCHEMA='gmc-s01-owned-two-note-probe-v2';
const desire=(client,sequence)=>'S-01 R66 pair '+client+':'+sequence;
const assert=require('node:assert/strict');
function fixture(mode){
 const nonce=(mode==='legacy'?'1':'2').repeat(32);
 const target=[{ContractId:1,PositionId:2500},{ContractId:2,PositionId:5000}];
 function edit(client,seq){return {Client:client,Sequence:seq,Target:target[client],Original:desire(client,seq-1),Expected:desire(client,seq),Actual:desire(client,seq),RequestStart:seq*10+client,RequestEnd:seq*10+client+3};}
 return {Status:'PASS',FailureType:'',SourceSha:'a'.repeat(40),Nonce:nonce,
  Database:'GmcSmetaPilot_SqlConcur_'+nonce.slice(0,12),DatabaseCreated:true,DatabaseRetained:true,DatabaseDeleted:false,HostsTouched:false,
  Documents:2,RowsPerDocument:2500,AdditionalKsDocuments:0,AdditionalKsRowsPerDocument:0,
  Schema32Writer:mode==='scoped',SchemaReview:false,ProtocolProbe:false,
  PairedNote:{Schema:SCHEMA,Mode:mode,Clients:2,LeftObservedWriteConnections:31,RightObservedWriteConnections:31,StopwatchFrequency:10000000,
   Pairs:Array.from({length:30},(_,i)=>({Left:edit(0,i+1),Right:edit(1,i+1),RequestIntervalsOverlap:true})),
   WriteTransports:[0,1].flatMap(c=>Array.from({length:31},(_,s)=>({
     Client:c,Sequence:s,ConnectionIdHash:(c*31+s).toString(16).toUpperCase().padStart(64,'0')})))}};
}
const l=fixture('legacy'), s=fixture('scoped');
assert.deepEqual(compare(l,s).hostRequestOverlapPairs,{legacy:30,scoped:30});
for(const p of s.PairedNote.Pairs){p.Right.RequestStart=p.Left.RequestEnd;p.Right.RequestEnd=p.Right.RequestStart+1;p.RequestIntervalsOverlap=false;}
assert.equal(compare(l,s).hostRequestOverlapPairs.scoped,0);
// The controller's interval is only its Commit callback, never capture/readback or UI time.
function timed(mode,frequency){
 const r=fixture(mode), factor=frequency/1000;
 r.PairedNote.StopwatchFrequency=frequency;
 for(const [i,p] of r.PairedNote.Pairs.entries()){
  const start=(i+1)*100*factor;
  p.Left.RequestStart=p.Right.RequestStart=start;
  p.Left.RequestEnd=start+(30-i)*factor;
  p.Right.RequestEnd=start+(i+1)*2*factor;
 }
 return r;
}
const metrics=compare(timed('legacy',1000),timed('scoped',2000));
const expected=[{client:0,samples:30,p50:15.5,p95:29,max:30},{client:1,samples:30,p50:31,p95:58,max:60}];
assert.deepEqual(metrics.hostCommitCallbackMs,{legacy:expected,scoped:expected});
assert.equal(metrics.budgetAssessment.status,'NOT_EVALUATED');
assert.equal(metrics.verifiedPairedBenchmark,false);
assert.equal(metrics.verifiedSqlTransactionOverlap,false);
const zero=fixture('scoped');
for(const p of zero.PairedNote.Pairs){p.Left.RequestEnd=p.Left.RequestStart;p.RequestIntervalsOverlap=false;}
assert.deepEqual(compare(l,zero).hostCommitCallbackMs.scoped[0],{client:0,samples:30,p50:0,p95:0,max:0});
const bad=[
 r=>r.Status='FAIL',r=>r.FailureType='failed',r=>r.SourceSha='b'.repeat(40),r=>r.Database='office',
 r=>r.PairedNote.Schema='gmc-s01-owned-two-note-probe-v1',r=>r.PairedNote.Clients=1,
 r=>r.PairedNote.Pairs.pop(),r=>r.PairedNote.Pairs[1].Left.Sequence=1,
 r=>r.PairedNote.Pairs[0].Right.Original='bad warmup',r=>r.PairedNote.Pairs[2].Left.Actual='failed readback',
 r=>r.PairedNote.Pairs[3].Right.Target={ContractId:9,PositionId:6000},
 r=>r.PairedNote.Pairs.forEach(p=>p.Right.Target={ContractId:9,PositionId:6000}),
 r=>r.PairedNote.Pairs[0].RequestIntervalsOverlap=false,
 r=>r.PairedNote.Pairs[1].Left.RequestStart=1,
 r=>r.PairedNote.WriteTransports[31].ConnectionIdHash=r.PairedNote.WriteTransports[0].ConnectionIdHash,
 r=>r.PairedNote.WriteTransports[0].Sequence=1,
 r=>r.PairedNote.WriteTransports.pop(),
 r=>{r.Nonce=l.Nonce;r.Database=l.Database;},
 r=>{r.Nonce=l.Nonce.slice(0,12)+'2'.repeat(20);r.Database=l.Database;},
 r=>r.PairedNote.StopwatchFrequency=0,r=>r.PairedNote.StopwatchFrequency=1.5,
 r=>r.PairedNote.Pairs[0].Left.RequestEnd=1,
 r=>r.PairedNote.Pairs[29].Left.RequestEnd=Number.MAX_SAFE_INTEGER+1];
for(const change of bad){const x=fixture('scoped');change(x);assert.throws(()=>compare(l,x));}
console.log((bad.length+4)+' owner-report replay scenarios passed');
