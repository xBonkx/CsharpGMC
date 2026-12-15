#!/usr/bin/env node
'use strict';
const fs=require('node:fs');
const SCHEMA='gmc-s01-owned-two-note-probe-v2';
const desire=(client,sequence)=>'S-01 R66 pair '+client+':'+sequence;
const positive=x=>Number.isSafeInteger(x)&&x>0;
const exactHex=(value,length,pattern)=>typeof value==='string' && value.length===length && pattern.test(value);
const emptyArray=value=>Array.isArray(value)&&value.length===0;
const same=(a,b)=>a.ContractId===b.ContractId&&a.PositionId===b.PositionId;
function need(ok,msg){if(!ok)throw Error(msg);}
// Match BenchmarkStatistics: median of the middle two, nearest-rank p95.
// Sort the exact tick durations, then convert using this arm's own frequency.
function summarize(ticks,frequency,client){
  const sorted=ticks.slice().sort((a,b)=>a-b), n=sorted.length;
  const ms=t=>t*1000/frequency;
  return {client,samples:n,p50:(ms(sorted[Math.floor((n-1)/2)])+ms(sorted[Math.floor(n/2)]))/2,
    p95:ms(sorted[Math.ceil(n*0.95)-1]),max:ms(sorted[n-1])};
}
function arm(report,mode){
  const pair=report?.PairedNote;
  need(report?.Status==='PASS' && report.FailureType==='' &&
    exactHex(report.SourceSha,40,/^[a-f0-9]+$/) && report.SourceSha!=='0'.repeat(40) &&
    exactHex(report.Nonce,32,/^[a-f0-9]+$/) && report.Nonce!=='0'.repeat(32) &&
    report.Database==='GmcSmetaPilot_SqlConcur_'+report.Nonce.slice(0,12) &&
    report.DatabaseCreated===true && report.DatabaseRetained===true &&
    report.DatabaseDeleted===false && report.HostsTouched===false &&
    report.Documents===2 && report.RowsPerDocument===2500 &&
    report.AdditionalKsDocuments===0 && report.AdditionalKsRowsPerDocument===0 &&
    report.Schema32Writer===(mode==='scoped') && report.SchemaReview===false && report.ProtocolProbe===false,
    'not a complete owned '+mode+' report');
  // The paired producer returns before the ordinary baseline and serial-note paths.
  // Reject mixed evidence instead of letting unrelated metrics masquerade as paired phases.
  need(emptyArray(report.ProtocolResults) && emptyArray(report.Metrics) && emptyArray(report.Samples) &&
    report.NoteObservation===null && report.NoteTraceContract===null &&
    report.NoteUnfinishedProviderPhases===null && report.NoteProviderEvidence===null &&
    Array.isArray(report.ProviderSamples),'mixed or incomplete paired envelope');
  need(pair?.Schema===SCHEMA && pair.Mode===mode && pair.Clients===2 &&
    pair.LeftObservedWriteConnections===31 && pair.RightObservedWriteConnections===31 &&
    positive(pair.StopwatchFrequency) && Array.isArray(pair.Pairs) && pair.Pairs.length===30 &&
    Array.isArray(pair.WriteTransports) && pair.WriteTransports.length===62,'missing measured pair or transport evidence');
  const ids=new Set(), coordinates=new Set();
  for(const a of pair.WriteTransports){
    const c=a.Client,s=a.Sequence;
    const coordinate=c+':'+s;
    need([0,1].includes(c) && Number.isInteger(s) && s>=0 && s<=30 &&
      exactHex(a.ConnectionIdHash,64,/^[A-F0-9]+$/) && !ids.has(a.ConnectionIdHash) &&
      !coordinates.has(coordinate),'ambiguous write transport at '+coordinate);
    ids.add(a.ConnectionIdHash); coordinates.add(coordinate);
  }
  const targets=[pair.Pairs[0].Left?.Target,pair.Pairs[0].Right?.Target];
  need(targets.every(t=>positive(t?.ContractId)&&positive(t?.PositionId)) &&
    targets[0].ContractId!==targets[1].ContractId && targets[0].PositionId!==targets[1].PositionId,
    'clients must use different owned documents and positions');
  let priorEnd=0;
  let overlapPairs=0;
  const durations=[[],[]];
  for(let i=0;i<30;i++){
    const p=pair.Pairs[i], seq=i+1;
    const lanes=[p.Left,p.Right];
    for(let c=0;c<2;c++){
      const e=lanes[c];
      need(e?.Client===c && e.Sequence===seq && e.Target && same(e.Target,targets[c]) &&
        e.Original===desire(c,seq-1) && e.Expected===desire(c,seq) && e.Actual===e.Expected &&
        positive(e.RequestStart) && positive(e.RequestEnd) &&
        e.RequestStart>=priorEnd && e.RequestEnd>=e.RequestStart,'unexpected source/write/readback for '+c+':'+seq);
      durations[c].push(e.RequestEnd-e.RequestStart);
    }
    const overlap=Math.max(p.Left.RequestStart,p.Right.RequestStart)<Math.min(p.Left.RequestEnd,p.Right.RequestEnd);
    need(p.RequestIntervalsOverlap===overlap,'host interval overlap differs from raw evidence');
    overlapPairs+=Number(overlap);
    priorEnd=Math.max(p.Left.RequestEnd,p.Right.RequestEnd);
  }
  return {targets,ids,overlapPairs,hostCommitCallbackMs:durations.map((ticks,client)=>summarize(ticks,pair.StopwatchFrequency,client))};
}
function compare(legacy,scoped){
  const l=arm(legacy,'legacy'),s=arm(scoped,'scoped');
  need(legacy.SourceSha===scoped.SourceSha && legacy.Nonce!==scoped.Nonce && legacy.Database!==scoped.Database &&
    l.targets.every((t,i)=>same(t,s.targets[i])),'source, owned fixture uniqueness, or native targets differ');
  // Each owned run disables pooling. An identical provider identity in another
  // fixture is repeated evidence, even if its coordinate or nonce was changed.
  need(![...l.ids].some(id=>s.ids.has(id)),'reused write transport across comparison arms');
  return {schema:'gmc-s01-owned-two-note-comparison-v1',sourceSha:legacy.SourceSha,measuredPairsPerArm:30,
    hostRequestOverlapPairs:{legacy:l.overlapPairs,scoped:s.overlapPairs},
    hostCommitCallbackMs:{legacy:l.hostCommitCallbackMs,scoped:s.hostCommitCallbackMs},
    // One arm each, commit callback only: neither an end-to-end comparison nor a budget gate.
    budgetAssessment:{status:'NOT_EVALUATED',missing:['matched_environment','three_repetitions',
      'capture_and_readback_timing','provider_phase_counts','ui_and_resource_metrics','physical_sql_overlap']},
    verifiedPairedBenchmark:false,verifiedSqlTransactionOverlap:false};
}
function load(path){
  if(fs.statSync(path).size>16*1024*1024)throw Error('report exceeds 16 MiB');
  return JSON.parse(fs.readFileSync(path,'utf8').replace(/^\uFEFF/,''));
}
if(require.main===module){
  try{
    if(process.argv.length!==4)throw Error('Usage: node compare_owned_pair.cjs legacy-baseline.json scoped-baseline.json');
    console.log(JSON.stringify(compare(load(process.argv[2]),load(process.argv[3])),null,2));
  }catch(e){console.error('R66: '+e.message);process.exitCode=2;}
}
module.exports={compare};
