# Read-only observer of real S-01 SQL requests. It does NOT start the application
# or run a benchmark; open the exact requested KP in an independent test process
# only after READY. Repeat small and large at the same returned checkpoint.
# No XE / Query Store changes, hints, cache flush, DML, credentials or raw SQL/plan logs.
[CmdletBinding(DefaultParameterSetName='Observe')]
param(
    [Parameter(Mandatory,ParameterSetName='Observe')][string]$ApprovedTargetJson,
    [Parameter(Mandatory,ParameterSetName='Observe')][string]$Deployment,
    [Parameter(Mandatory,ParameterSetName='LocalDb')][switch]$OwnedLocalDbFixture,
    [Parameter(ParameterSetName='LocalDb')][switch]$ReadGraphPlanCache,
    [Parameter(ParameterSetName='LocalDb')][switch]$CompareEstimatePositions,
    [Parameter(ParameterSetName='LocalDb')][switch]$CompareEstimateOpeningProjection,
    [Parameter(ParameterSetName='LocalDb')][switch]$CompareSmrRootEvidence,
    [Parameter(ParameterSetName='LocalDb')][switch]$CompareFinancialGraphPositions,
    [Parameter(Mandatory,ParameterSetName='LocalDb')][string]$Instance,
    [Parameter(Mandatory,ParameterSetName='LocalDb')][string]$Nonce,
    [Parameter(Mandatory,ParameterSetName='LocalDb')][guid]$DatabaseGuid,
    [Parameter(Mandatory,ParameterSetName='LocalDb')][ValidateRange(0,9223372036854775807)][long]$TrackingBeginVersion,
    [Parameter(Mandatory,ParameterSetName='LocalDb')][ValidateRange(1,2147483647)][int]$JournalTableId,
    [Parameter(Mandatory,ParameterSetName='LocalDb')][ValidateRange(0,9223372036854775807)][long]$CheckpointFloor,
    [Parameter(Mandatory,ParameterSetName='Observe')][Parameter(Mandatory,ParameterSetName='LocalDb')][guid]$Epoch,
    [Parameter(Mandatory,ParameterSetName='Observe')][Parameter(Mandatory,ParameterSetName='LocalDb')][ValidateRange(1,2147483647)][int]$Document,
    [Parameter(Mandatory,ParameterSetName='Observe')][Parameter(Mandatory,ParameterSetName='LocalDb')][ValidateSet('small','large')][string]$Case,
    [Parameter(Mandatory,ParameterSetName='Observe')][Parameter(Mandatory,ParameterSetName='LocalDb')][ValidateRange(0,9223372036854775807)][long]$ExpectedJournalRows,
    [Parameter(Mandatory,ParameterSetName='Observe')][Parameter(Mandatory,ParameterSetName='LocalDb')][string]$OutFile,
    [Parameter(Mandatory,ParameterSetName='Observe')][Parameter(Mandatory,ParameterSetName='LocalDb')][switch]$DisposableCopy,
    [ValidateRange(5,180)][int]$Seconds=90,
    [ValidateRange(100,2000)][int]$PollMilliseconds=250,
    [ValidateRange(0,2147483647)][int]$AppProcessId=0,
    [Parameter(Mandatory,ParameterSetName='SelfCheck')][switch]$SelfCheck
)
$ErrorActionPreference='Stop'
function Normalize([string]$Sql) { ($Sql.Trim().TrimEnd(';').Trim() -replace '\s+',' ') }
# Exact code-owned SELECT templates from EstimateReader.CreateLoadCommand /
# ReadSqlDocumentAsync / Workspace.AppendDocumentMetadataQuery. Only these
# known strings may leave the process; unknown statements get offsets, length
# and SQL Server's structural query hash, never arbitrary literals or names.
$templates=@{}
function Register-Template([string]$Name,[string]$Sql) {
    $text=Normalize $Sql
    $templates[$text]=@{name=$Name;statement=$text}
}
$head='SELECT c.id, c.kind, c.number, c.[date], c.name, o.name, COALESCE(co.name, ''''), c.form, c.smr_mode, c.vat_rate, c.locked, c.locked_by, COALESCE(c.kp_phase, ''''), c.smr_amount, c.smr_percent, c.transport_amount, c.pnr_amount, c.declared_material, c.declared_total FROM contracts c JOIN objects o ON o.id = c.object_id LEFT JOIN companies co ON co.id = c.company_id WHERE c.id = @id'
$stage=', CASE WHEN c.stage_of IS NULL AND EXISTS (SELECT 1 FROM contracts st WHERE st.stage_of=c.id AND st.stage_sum IS NOT NULL AND ISNULL(st.stage_rest,0)=0) THEN 1 ELSE 0 END AS money_from_stages FROM contracts c JOIN objects'
foreach($discount in @($false,$true)){
    $h=if($discount){$head.Replace('c.declared_total ','c.declared_total, c.discount_percent ')}else{$head}
    Register-Template 'estimate.head' ($h.Replace('FROM contracts c JOIN objects',$stage))
}
Register-Template 'estimate.tags' 'SELECT [key], rules FROM tags'
foreach($native in @('',', stage_sys_src')){
    Register-Template 'estimate.systems' ('SELECT id, name, parent_id, "order", smr_amount, source_num'+$native+' FROM systems WHERE contract_id = @id ORDER BY "order", id')
}
$estimateFields='SELECT p.id, p.system_id, p.parent_id, p.num, p.name, p.unit, p.qty, p.price, p.purchase_price, p.out_of_kp, p.note, p."order", p.work_price, p.area_manual, p.basis, p.extra_json, p.formulas, p.cost_color'
$estimateFrom=' FROM positions p JOIN systems sy ON sy.id = p.system_id WHERE sy.contract_id = @id'
$estimateDeclare='DECLARE @estimatePositionKeys TABLE (seq bigint NOT NULL PRIMARY KEY CLUSTERED, id bigint NOT NULL)'
$estimateKeys='INSERT INTO @estimatePositionKeys (seq,id) SELECT ROW_NUMBER() OVER (ORDER BY p."order", p.id), p.id'+$estimateFrom
$estimateFetch=' FROM @estimatePositionKeys k INNER LOOP JOIN positions p ON p.id=k.id ORDER BY k.seq OPTION (FORCE ORDER, MAXDOP 1)'
$estimateNative=', p.stage_src';$estimateIdentity=$estimateNative+',p.catalog_item_id AS identity_catalog_item_id'
$estimateOld=$estimateFrom+' ORDER BY p."order", p.id'
Register-Template 'estimate.positions.keys' $estimateKeys
foreach($native in @('',$estimateNative,$estimateIdentity)){
    Register-Template 'estimate.positions' ($estimateFields+$native+$estimateOld)
    if($native){ Register-Template 'estimate.positions.ordered' ($estimateFields+$native+$estimateFetch) }
}
# Native graph capture is a later statement in the Estimate cell identity batch,
# not the estimate DTO positions SELECT. Only these exact code-owned routes.
$graphColumns='SELECT p.id,p.name,p.unit,p.system_id,p.stage_src,p.parent_id,p.out_of_kp,p.qty,p.price,p.purchase_price,p.formulas,p.work_price,p.work_sell,p.work_cost'
$fullGraph=$graphColumns+' FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id ORDER BY p.id'
$smallGraph=$graphColumns+' FROM @smallGraphPositions k INNER LOOP JOIN dbo.positions p ON p.id=k.id ORDER BY k.id OPTION (FORCE ORDER, MAXDOP 1)'
$smallIds='SELECT TOP (65) p.id FROM dbo.systems s JOIN dbo.positions p ON p.system_id=s.id WHERE s.contract_id=@id'
$boundedGraphKeys='INSERT INTO @smallGraphPositions (id) SELECT TOP (4097) p.id FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id OPTION (LOOP JOIN, MAXDOP 1)'
Register-Template 'financial.positions.bounded.ids' $boundedGraphKeys
# Exact canonical read-side SqlServerSmrMode.RootEvidenceSql projection, never collateral/Undo.
$smrCols='p.work_price,p.work_sell,CASE WHEN DATALENGTH(p.formulas)>@formulaByteLimit THEN NULL ELSE p.formulas END,p.qty,p.id,p.system_id,p.out_of_kp,CONVERT(bit,CASE WHEN DATALENGTH(p.formulas)>@formulaByteLimit THEN 1 ELSE 0 END)'
$smrFrom=' FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id WHERE sy.contract_id=@id AND p.parent_id IS NULL AND ISNULL(p.out_of_kp,0)=0'
$smrOrder='p.system_id,p.[order],p.id'
$smrOriginal='SELECT TOP (@rootLimit) '+$smrCols+$smrFrom+' ORDER BY '+$smrOrder
$smrDeclare='DECLARE @smrRootKeys TABLE (seq bigint NOT NULL PRIMARY KEY CLUSTERED,id bigint NOT NULL)'
$smrKeys='INSERT INTO @smrRootKeys (seq,id) SELECT TOP (@rootLimit) ROW_NUMBER() OVER (ORDER BY '+$smrOrder+'),p.id'+$smrFrom+' ORDER BY '+$smrOrder
$smrFetch='SELECT '+$smrCols+' FROM @smrRootKeys k INNER LOOP JOIN dbo.positions p ON p.id=k.id ORDER BY k.seq OPTION (FORCE ORDER, MAXDOP 1)'
Register-Template 'smr.roots.original' $smrOriginal
Register-Template 'smr.roots.keys' $smrKeys
Register-Template 'smr.roots.ordered' $smrFetch
Register-Template 'financial.positions.full' $fullGraph
Register-Template 'financial.positions.small' $smallGraph
Register-Template 'financial.positions.small.ids' ('INSERT INTO @smallGraphPositions (id) '+$smallIds)
# Pinned provider template (source code only; never captured from a database).
# Derive the new whitelist from the same exact blocks; a changed predicate is not accepted.
$openingOriginalRaw=(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'EstimateOpeningProjection.2b60c23.sql') -Raw).Trim()
$openingOriginal=Normalize $openingOriginalRaw
$openingPrefix='(@contract bigint,@mask int,@rootLimit int)'
$openingDeclare='DECLARE @openingOwner TABLE (id bigint NOT NULL PRIMARY KEY,epoch uniqueidentifier NULL)'
$openingInsert='INSERT INTO @openingOwner (id,epoch) SELECT c.id,pm.epoch FROM dbo.contracts c JOIN dbo.objects o ON o.id=c.object_id CROSS JOIN dbo.gmc_write_protocol pm '
$openingEdges='AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id) AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)'
$rootVisible='AND ISNULL(p.out_of_kp,0)=0'
$openingFields=$openingOriginal.Substring(0,$openingOriginal.IndexOf(' FROM dbo.positions p JOIN dbo.systems sy'))
$openingWhere=$openingOriginal.Substring($openingOriginal.IndexOf('WHERE c.id=@contract'))
$rootIndex=$openingWhere.IndexOf(' AND p.parent_id IS NULL')
$openingInsert+=$openingWhere.Substring(0,$rootIndex).Replace(' '+$rootVisible,'')+' '+$openingEdges
$openingRows=$openingFields+' FROM @openingOwner pm JOIN dbo.contracts c ON c.id=pm.id JOIN dbo.systems sy ON sy.contract_id=c.id JOIN dbo.positions p ON p.system_id=sy.id WHERE ISNULL(p.out_of_kp,0)=0'+$openingWhere.Substring($rootIndex).Replace(' '+$openingEdges,'')
$openingRootDeclare='DECLARE @openingRootKeys TABLE (id bigint NOT NULL PRIMARY KEY);DECLARE @openingIncoming TABLE (id bigint NOT NULL PRIMARY KEY);DECLARE @openingEligibleKeys TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED,system_id bigint NOT NULL);DECLARE @openingDisplayKeys TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED,system_name nvarchar(255) NULL);DECLARE @openingEligibleCount int;DECLARE @openingRootCount int=0;'
$openingEmpty=$openingRows.Substring(0,$openingRows.IndexOf(' WHERE ISNULL(p.out_of_kp,0)=0'))+' WHERE 1=0 ORDER BY p.id'
$openingRootKeys='INSERT INTO @openingRootKeys (id) SELECT TOP (@rootLimit) p.id FROM @openingOwner pm JOIN dbo.systems sy ON sy.contract_id=pm.id JOIN dbo.positions p ON p.system_id=sy.id WHERE ISNULL(p.out_of_kp,0)=0 AND p.parent_id IS NULL AND p.stage_src IS NULL'
$openingIncoming='INSERT INTO @openingIncoming (id) SELECT k.id FROM @openingRootKeys k INNER HASH JOIN dbo.positions ch ON ch.parent_id=k.id UNION SELECT k.id FROM @openingRootKeys k INNER HASH JOIN dbo.positions ch ON ch.stage_src=k.id'
$openingPositionEdges='AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)'
$openingKeyed=$openingFields+' FROM @openingRootKeys k JOIN dbo.positions p ON p.id=k.id JOIN dbo.systems sy ON sy.id=p.system_id JOIN dbo.contracts c ON c.id=sy.contract_id JOIN @openingOwner pm ON pm.id=c.id WHERE NOT EXISTS(SELECT 1 FROM @openingIncoming child WHERE child.id=p.id)'+$openingWhere.Substring($rootIndex).Replace(' '+$openingEdges,'').Replace(' AND p.parent_id IS NULL AND p.stage_src IS NULL','').Replace(' '+$openingPositionEdges,'')
$openingDisplayKeys='INSERT INTO @openingDisplayKeys (id,system_name) SELECT k.id,sy.name FROM @openingEligibleKeys k INNER HASH JOIN dbo.systems sy ON sy.id=k.system_id WHERE sy.contract_id=@contract'
$openingEligibleKeys='INSERT INTO @openingEligibleKeys (id,system_id) SELECT p.id,sy.id'+$openingKeyed.Substring($openingFields.Length).Replace(' ORDER BY p.id','')
$openingMetadataTypes="NOT EXISTS( SELECT 1 FROM (VALUES (OBJECT_ID(N'dbo.contracts'),N'object_id',127,NULL), (OBJECT_ID(N'dbo.contracts'),N'name',231,NULL), (OBJECT_ID(N'dbo.contracts'),N'form',231,NULL), (OBJECT_ID(N'dbo.systems'),N'id',127,NULL), (OBJECT_ID(N'dbo.systems'),N'name',231,510), (OBJECT_ID(N'dbo.tags'),N'rules',231,NULL) ) required(object_id,column_name,type_id,max_bytes) WHERE NOT EXISTS(SELECT 1 FROM sys.columns native WHERE native.object_id=required.object_id AND native.name=required.column_name AND native.system_type_id=required.type_id AND native.user_type_id=required.type_id AND (required.max_bytes IS NULL OR native.max_length BETWEEN 2 AND required.max_bytes)) )"
$openingOwnerFieldDeclare='DECLARE @openingEpoch uniqueidentifier,@openingObject bigint,@openingName nvarchar(max),@openingForm nvarchar(max),@openingTagRules nvarchar(max);'
$openingOwnerFields='SELECT @openingEpoch=pm.epoch,@openingObject=c.object_id,@openingName=c.name,@openingForm=c.form, @openingTagRules=(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form) FROM @openingOwner pm JOIN dbo.contracts c ON c.id=pm.id'
$openingFetch=$openingFields.Replace('pm.epoch,p.system_id,c.object_id,','@openingEpoch AS epoch,p.system_id,@openingObject AS object_id,').Replace(',c.name,sy.name,c.form,p.id,',',@openingName AS name,k.system_name AS name,@openingForm AS form,p.id,').Replace('(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form)','CAST(@openingTagRules AS nvarchar(max))')+' FROM @openingDisplayKeys k INNER LOOP JOIN dbo.positions p ON p.id=k.id ORDER BY k.id'
$openingNew=$openingDeclare+';'+$openingInsert+';'+$openingRootDeclare+'IF EXISTS(SELECT 1 FROM @openingOwner) BEGIN '+$openingRootKeys+';SET @openingRootCount=@@ROWCOUNT;END;IF @openingRootCount=0 BEGIN '+$openingEmpty+';END ELSE IF @openingRootCount<@rootLimit BEGIN '+$openingIncoming+';IF '+$openingMetadataTypes+' BEGIN '+$openingEligibleKeys+';SET @openingEligibleCount=@@ROWCOUNT;IF @openingEligibleCount>0 BEGIN '+$openingDisplayKeys+';IF @@ROWCOUNT=@openingEligibleCount BEGIN '+$openingOwnerFieldDeclare+$openingOwnerFields+';'+$openingFetch+';END ELSE BEGIN '+$openingKeyed+';END;END ELSE BEGIN '+$openingEmpty+';END;END ELSE BEGIN '+$openingKeyed+';END;END ELSE BEGIN '+$openingRows+';END;'
Register-Template 'opening.original' $openingOriginal
Register-Template 'opening.owner' $openingInsert
Register-Template 'opening.rows' $openingRows
Register-Template 'opening.root.keys' $openingRootKeys
Register-Template 'opening.empty' $openingEmpty
Register-Template 'opening.incoming' $openingIncoming
Register-Template 'opening.keyed.previous' $openingKeyed
Register-Template 'opening.eligible.keys' $openingEligibleKeys
Register-Template 'opening.display.keys' $openingDisplayKeys
Register-Template 'opening.owner.fields' $openingOwnerFields
Register-Template 'opening.keyed' $openingFetch
$meta='SELECT c.id,c.object_id,c.kind,c.number,c.[date],c.name,c.locked,c.stage_of,c.stage_no,c.stage_rest,c.kp_phase,c.base_contract_id,c.[order],c.company_id'
$archive=',(SELECT CONVERT(nvarchar(32),m.[value]) FROM dbo.meta m WHERE m.[key]=N''gmc_kp_archived:'' + CONVERT(nvarchar(32),c.id))'
$suffix=' WHERE c.id=@contract ORDER BY c.object_id,c.[order],c.id'
Register-Template 'estimate.metadata' ($meta+$archive+' FROM dbo.contracts c'+$suffix)
Register-Template 'estimate.metadata.legal' ($meta+',c.agreement_id,a.id,a.number,a.agreement_date,a.company_id,c.annex_number'+$archive+' FROM dbo.contracts c LEFT JOIN dbo.agreements a ON a.id=c.agreement_id AND a.object_id=c.object_id AND a.archived=0'+$suffix)
function Resolve-Statement([string]$Batch,[int]$Start,[int]$End) {
    # DMV offsets are UTF-16 bytes. Slice .NET chars, NOT SQL SUBSTRING's
    # collation-dependent character units. Do not output the batch.
    if(!$Batch -or $Start -lt 0 -or $Start%2 -ne 0 -or ($End -ne -1 -and ($End -lt $Start -or $End%2 -ne 0))){
        return @{name='unavailable';statement=$null;chars=0}
    }
    $first=[int]($Start/2)
    if($first -ge $Batch.Length){return @{name='unavailable';statement=$null;chars=0}}
    $count=if($End -eq -1){$Batch.Length-$first}else{[Math]::Min($Batch.Length-$first,[int](($End-$Start)/2+1))}
    $active=Normalize ($Batch.Substring($first,$count))
    if($templates.ContainsKey($active)){
        return @{name=$templates[$active].name;statement=$templates[$active].statement;chars=$active.Length}
    }
    return @{name='unclassified';statement=$null;chars=$active.Length}
}
function Number-Attribute($Node,[string]$Name){
    if($null -eq $Node){return $null}
    [double]$value=0
    if([double]::TryParse($Node.GetAttribute($Name),[Globalization.NumberStyles]::Float,
        [Globalization.CultureInfo]::InvariantCulture,[ref]$value) -and ![double]::IsInfinity($value) -and ![double]::IsNaN($value)){return $value}
    return $null
}
function Same-OwnerParameter([string]$Value,[int]$Owner){
    if($Value -notmatch '^\(?\s*([0-9]+)\s*\)?$'){return $null}
    [long]$native=0
    if(![long]::TryParse($Matches[1],[ref]$native)){return $null}
    return ($native -eq $Owner)
}
function Plan-Evidence([string]$Xml,[string]$QueryHash,[int]$Owner){
    if(!$Xml){return @{available=$false;reason='plan_evicted_or_unavailable'}}
    if($Xml -match '<!DOCTYPE|<!ENTITY'){return @{available=$false;reason='unsupported_xml'}}
    try{
        $x=New-Object System.Xml.XmlDocument
        $x.XmlResolver=$null
        $x.LoadXml($Xml)
        $ns=New-Object System.Xml.XmlNamespaceManager($x.NameTable)
        $ns.AddNamespace('p','http://schemas.microsoft.com/sqlserver/2004/07/showplan')
        $st=@($x.SelectNodes('//p:StmtSimple',$ns)|Where-Object {$_.GetAttribute('QueryHash') -ieq $QueryHash})
        if($st.Count -ne 1){return @{available=$false;reason='active_statement_not_exactly_identified'}}
        $s=$st[0]
        $plan=$s.SelectSingleNode('p:QueryPlan',$ns)
        $grant=$s.SelectSingleNode('p:QueryPlan/p:MemoryGrantInfo',$ns)
        $m=[ordered]@{}
        foreach($attr in 'SerialRequiredMemory','SerialDesiredMemory','RequiredMemory','DesiredMemory','RequestedMemory','GrantedMemory','MaxUsedMemory'){
            $m[$attr]=Number-Attribute $grant $attr
        }
        $operators=@($s.SelectNodes('.//p:RelOp',$ns))
        $interesting=@($operators|Where-Object {$_.GetAttribute('PhysicalOp') -in @('Sort','Hash Match','Index Scan','Clustered Index Scan','Table Scan','Index Seek','Clustered Index Seek','Nested Loops','Merge Join','Table Spool','Index Spool','Window Aggregate','Stream Aggregate')})
        $physical=@('Sort','Hash Match','Index Scan','Clustered Index Scan','Table Scan','Index Seek','Clustered Index Seek','Nested Loops','Merge Join','Table Spool','Index Spool','Window Aggregate','Stream Aggregate')
        $logical=@('Sort','Distinct Sort','Inner Join','Left Outer Join','Right Outer Join','Left Semi Join','Right Semi Join','Left Anti Semi Join','Right Anti Semi Join','Aggregate','Index Scan','Clustered Index Scan','Table Scan','Index Seek','Clustered Index Seek','Lazy Spool','Eager Spool','Window Aggregate')
        $tables=@('[positions]','[systems]','[contracts]','[objects]','[companies]','[agreements]','[meta]','[tags]','[procurement]','[gmc_write_runtime]','[gmc_write_protocol]','[gmc_write_operations]','[gmc_write_adapters]','[gmc_write_guard_manifest]')
        $ops=@(foreach($op in ($interesting|Select-Object -First 80)){
            $object=$op.SelectSingleNode('./*/p:Object',$ns)
            $table=if($null -eq $object){$null}elseif($object.GetAttribute('Table') -in $tables){$object.GetAttribute('Table')}else{'[other]'}
            $po=$op.GetAttribute('PhysicalOp');$lo=$op.GetAttribute('LogicalOp')
            [ordered]@{physical=if($po -in $physical){$po}else{'other'};logical=if($lo -in $logical){$lo}else{'other'};
                node=Number-Attribute $op 'NodeId';rows=Number-Attribute $op 'EstimateRows';rowsNoGoal=Number-Attribute $op 'EstimateRowsWithoutRowGoal';
                rowSizeBytes=Number-Attribute $op 'AvgRowSize';cost=Number-Attribute $op 'EstimatedTotalSubtreeCost';table=$table}
        })
        $parameters=@(foreach($p in $s.SelectNodes('.//p:ParameterList/p:ColumnReference',$ns)){
            $parameter=$p.GetAttribute('Column')
            if($parameter -in @('@id','@contract')){
                [ordered]@{parameter=$parameter;compiledForExpectedOwner=Same-OwnerParameter ($p.GetAttribute('ParameterCompiledValue')) $Owner;
                    runtimeOwnerMatchIfPresent=Same-OwnerParameter ($p.GetAttribute('ParameterRuntimeValue')) $Owner}
            }
        })
        return [ordered]@{available=$true;kind='cached_compiled_statement_plan';estimateRows=Number-Attribute $s 'StatementEstRows';
            degreeOfParallelismIfPresent=Number-Attribute $plan 'DegreeOfParallelism';memoryGrantInfoKB=$m;
            operatorCount=$operators.Count;sortCount=@($operators|Where-Object {$_.GetAttribute('PhysicalOp') -eq 'Sort'}).Count;
            hashCount=@($operators|Where-Object {$_.GetAttribute('PhysicalOp') -eq 'Hash Match'}).Count;
            interestingOperatorCount=$interesting.Count;operators=$ops;parameterOwnerEvidence=$parameters}
    }catch{return @{available=$false;reason='plan_parse_failed'}}
}
if($SelfCheck){
    $sql=($templates.Values|Where-Object {$_.name -eq 'estimate.positions'}|Select-Object -First 1).statement
    $prefix="SELECT N'secret-value';"
    $batch=$prefix+$sql+';'
    $start=$prefix.Length*2;$end=($batch.Length-1)*2
    $route=Resolve-Statement $batch $start $end
    if($route.name -ne 'estimate.positions' -or $route.statement -ne $sql){throw 'Exact position statement parser failed'}
    # The observed old packet had (@id bigint) + 7656 chars before this exact
    # statement on Windows: offsets 15336..15864 inclusive, 265 raw/263 normalized.
    $raw=$fullGraph.Replace(' FROM dbo.positions',"`r`nFROM dbo.positions").Replace(' JOIN @owners',"`r`nJOIN @owners")
    $old=(' '*7668)+$raw+';';$matched=Resolve-Statement $old 15336 15864
    if($matched.name -ne 'financial.positions.full' -or $matched.chars -ne 263){throw 'Full financial statement offset recognition failed'}
    # Eighth Windows command: 49 parameter prefix + 4370 SmrOwnerSql(false) + LF + 632 header.
    $oldSmr=(' '*5052)+$smrOriginal+';';$matched=Resolve-Statement $oldSmr 10104 10944
    if($matched.name -ne 'smr.roots.original' -or $matched.chars -ne 421){throw 'SMR root offset recognition failed'}
    if((Resolve-Statement ($smrOriginal.Replace('ISNULL(p.out_of_kp,0)=0','p.out_of_kp=0')) 0 -1).name -ne 'unclassified'){throw 'Changed membership was classified'}
    foreach($name in 'financial.positions.small','financial.positions.small.ids','financial.positions.bounded.ids','smr.roots.keys','smr.roots.ordered','estimate.positions.keys','estimate.positions.ordered'){
        $expected=($templates.Values|Where-Object {$_.name -eq $name}|Select-Object -First 1).statement
        if((Resolve-Statement ($prefix+$expected+';') ($prefix.Length*2) -1).name -ne $name){throw 'Small financial statement recognition failed'}
    }
    # Actual ninth Windows provider text: 43-char preamble, 2444 raw, 2407 normalized.
    $windowsRaw=($openingOriginalRaw -replace '\r?\n',"`r`n")
    $matched=Resolve-Statement ($openingPrefix+$windowsRaw) 86 4972
    if($openingPrefix.Length -ne 43 -or $windowsRaw.TrimEnd(';').Length -ne 2444 -or $matched.chars -ne 2407 -or $matched.name -ne 'opening.original'){throw 'Whole owner opening offset recognition failed'}
    if((Resolve-Statement ($openingRows.Replace('ch.stage_src=p.id','ch.stage_src=0')) 0 -1).name -ne 'unclassified'){throw 'Changed incoming guard was classified'}
    if((Resolve-Statement ($openingIncoming.Replace('ON ch.stage_src=k.id','ON ch.stage_src IS NULL')) 0 -1).name -ne 'unclassified'){throw 'Changed incoming set was classified'}
    if((Resolve-Statement ($openingEmpty.Replace('WHERE 1=0','WHERE 1=1')) 0 -1).name -ne 'unclassified'){throw 'Changed empty shape was classified'}
    if((Resolve-Statement ($openingFetch.Replace('k.system_name AS name','p.name AS name')) 0 -1).name -ne 'unclassified'){throw 'Changed system name was classified'}
    if((Resolve-Statement ($openingOwnerFields.Replace('t.[key]=c.form','t.[key]=@openingForm')) 0 -1).name -ne 'unclassified'){throw 'Changed native tags comparison was classified'}
    if((Resolve-Statement ($openingDisplayKeys.Replace('sy.contract_id=@contract','sy.contract_id IS NULL')) 0 -1).name -ne 'unclassified'){throw 'Changed display owner was classified'}
    foreach($part in $openingInsert,$openingRows,$openingRootKeys,$openingIncoming,$openingKeyed,$openingEligibleKeys,$openingDisplayKeys,$openingOwnerFields,$openingFetch,$openingEmpty){
        if((Resolve-Statement $part 0 -1).name -notin 'opening.owner','opening.rows','opening.root.keys','opening.incoming','opening.keyed','opening.keyed.previous','opening.eligible.keys','opening.display.keys','opening.owner.fields','opening.empty'){throw 'New owner/root SQL not classified'}
    }
    $private=Resolve-Statement $batch 0 (($prefix.Length-1)*2)
    if($private.name -ne 'unclassified' -or $null -ne $private.statement){throw 'Unclassified statement was exposed'}
    $xml=@'
<ShowPlanXML xmlns="http://schemas.microsoft.com/sqlserver/2004/07/showplan"><BatchSequence><Batch><Statements><StmtSimple QueryHash="0x0102" StatementEstRows="47" StatementText="secret-value"><QueryPlan><MemoryGrantInfo SerialRequiredMemory="1000" SerialDesiredMemory="37768" /><RelOp PhysicalOp="Sort" LogicalOp="Sort" NodeId="1" AvgRowSize="999" EstimateRows="47"><Sort><Object Table="[SecretTable]" /></Sort></RelOp><ParameterList><ColumnReference Column="@id" ParameterCompiledValue="(42)" ParameterRuntimeValue="(11)" /></ParameterList></QueryPlan></StmtSimple></Statements></Batch></BatchSequence></ShowPlanXML>
'@
    $e=Plan-Evidence $xml '0x0102' 42
    $json=$e|ConvertTo-Json -Compress -Depth 9
    if(!$e.available -or $e.sortCount -ne 1 -or $e.memoryGrantInfoKB.SerialDesiredMemory -ne 37768 -or
       !$e.parameterOwnerEvidence[0].compiledForExpectedOwner -or $e.parameterOwnerEvidence[0].runtimeOwnerMatchIfPresent -ne $false -or
       $json.Contains('secret-value') -or $json.Contains('SecretTable')){throw 'Plan metric/sanitization self-check failed'}
    'PASS observer parser/redaction (offline, no SQL or application)'
    return
}
function Is-CanonicalNonce([string]$Value){
    if($Value -cnotmatch '^[0-9a-f]{32}$'){return $false}
    return ([guid]::ParseExact($Value,'N') -ne [guid]::Empty)
}
if(!$DisposableCopy -or $Epoch -eq [guid]::Empty){throw 'Exact disposable generation required'}
Add-Type -AssemblyName System.Data
$local=$PSCmdlet.ParameterSetName -ceq 'LocalDb'
try{
    $cs=New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    if($local){
        # Same canonical transport/catalog nonce ownership as
        # SqlWriteClientAdmission.RequireOwnedFixtureTarget. No runtime fallback.
        if(!$OwnedLocalDbFixture -or $Instance -cnotmatch '^GmcSqlConcur_[0-9a-f]{8}$' -or
            !(Is-CanonicalNonce $Nonce) -or $DatabaseGuid -eq [guid]::Empty -or
            $CheckpointFloor -lt $TrackingBeginVersion){throw 'Invalid exact LocalDB fixture input'}
        $db='GmcSmetaPilot_SqlConcur_'+$Nonce.Substring(0,12)
        $guid=$DatabaseGuid;$ownerNonce=$Nonce
        $cs['Data Source']='(localdb)\'+$Instance
        $cs.Encrypt=$false # local named pipe, as in the owned fixture harness
    }else{
        if(!(Is-CanonicalNonce $Deployment)){throw 'Invalid runtime deployment'}
        $config=Get-Content -LiteralPath $ApprovedTargetJson -Raw|ConvertFrom-Json
        $db=[string]$config.Database;$guid=[guid]$config.DatabaseGuid;$ownerNonce=$Deployment
        if($config.Server -cne $env:COMPUTERNAME -or $db -cnotmatch '^GmcSmetaPilot_(Test|TxMeasure)_[A-Za-z0-9_]+$' -or $guid -eq [guid]::Empty){throw 'Exact local runtime test database required'}
        $approved=New-Object System.Data.SqlClient.SqlConnectionStringBuilder ([string]$config.ConnectionString)
        if($approved['Initial Catalog'] -cne $db -or $approved['Data Source'] -cnotin @('localhost','tcp:localhost,1433') -or !$approved['Integrated Security'] -or
            $approved['User ID'] -or $approved.Password -or !$approved.Encrypt -or $approved.TrustServerCertificate -or
            $approved.AttachDBFilename -or $approved['Failover Partner'] -or $approved['User Instance'] -or $approved['Context Connection']){throw 'Unapproved runtime transport'}
        $cs['Data Source']=$approved['Data Source'];$cs.Encrypt=$true
    }
    # Construct only the reviewed local Windows transport. Never inherit
    # arbitrary connection-string options or credentials from the input file.
    $cs['Initial Catalog']=$db;$cs['Integrated Security']=$true;$cs.TrustServerCertificate=$false
    $cs.MultipleActiveResultSets=$false;$cs.Pooling=$false;$cs.Enlist=$false;$cs['Connect Timeout']=5;$cs.ConnectRetryCount=0
    $cs['Application Name']='GMC S01 read-only opening grant observer'
}catch{throw 'Exact approved local fixture/Windows-authenticated transport unavailable'}
$conn=New-Object System.Data.SqlClient.SqlConnection ($cs.ConnectionString)
function Add-Parameter($Command,[string]$Name,[System.Data.SqlDbType]$Type,$Value,[int]$Size=0){
    $p=if($Size -eq 0){$Command.Parameters.Add($Name,$Type)}else{$Command.Parameters.Add($Name,$Type,$Size)}
    $p.Value=$Value
}
function Read-Preflight {
    # One short, read-only Snapshot for exact deployment/generation and root
    # count. No advisory/admission lock and no mutation.
    $tx=$conn.BeginTransaction([System.Data.IsolationLevel]::Snapshot)
    $cmd=$conn.CreateCommand();$cmd.Transaction=$tx;$cmd.CommandTimeout=10
    $reader=$null
    try{
        # Branch SQL held separately because a nonce fixture has no runtime
        # registry. Never treat a failing runtime identity as a fixture.
        $common=@'
SET NOCOUNT ON;
IF CONVERT(varbinary(256),DB_NAME())<>CONVERT(varbinary(256),@db)
 OR NOT EXISTS(SELECT 1 FROM sys.database_recovery_status WHERE database_id=DB_ID() AND database_guid=@guid)
 OR NOT EXISTS(SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND state=0 AND compatibility_level>=130 AND snapshot_isolation_state=1 AND is_read_only=0)
 OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol p
     JOIN sys.change_tracking_tables ct ON ct.object_id=p.journal_table_object_id AND ct.begin_version=p.journal_tracking_begin_version
     WHERE p.id=1 AND p.protocol_version=2 AND p.epoch=@epoch AND p.journal_table_object_id=OBJECT_ID(N'dbo.gmc_write_operations'))
 OR NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32'
      AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'32'))
 OR NOT EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'agr10_schema_manifest'
      AND CONVERT(nvarchar(max),[value]) COLLATE Latin1_General_100_BIN2=N'AGR10-expand-1'
      AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'AGR10-expand-1'))
 OR NOT EXISTS(SELECT 1 FROM dbo.contracts WHERE id=@document AND kind=N'kp')
 THROW 51000,'Fixture generation or exact database identity not verified',1;
'@
        $identity=if($local){@'
-- Exact OwnedFixturePredicate / BindOwnedLaunchGeneration (Snapshot).
IF CONVERT(int,SERVERPROPERTY('IsLocalDB'))<>1
 OR (SELECT COUNT(*) FROM dbo.__pilot_provenance WHERE token=@nonce
     AND DATALENGTH(token)=DATALENGTH(@nonce)
     AND CONVERT(varbinary(80),token)=CONVERT(varbinary(80),@nonce)
     AND database_name=DB_NAME() AND server_name=@@SERVERNAME
     AND DATALENGTH(database_name)=DATALENGTH(DB_NAME())
     AND CONVERT(varbinary(256),database_name)=CONVERT(varbinary(256),DB_NAME())
     AND DATALENGTH(server_name)=DATALENGTH(@@SERVERNAME)
     AND CONVERT(varbinary(512),server_name)=CONVERT(varbinary(512),@@SERVERNAME))<>1
 OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_protocol p JOIN sys.change_tracking_tables ct
      ON ct.object_id=OBJECT_ID(N'dbo.gmc_write_operations',N'U')
     WHERE p.id=1 AND p.protocol_version=2 AND p.epoch=@epoch AND ct.begin_version=@begin
       AND ct.object_id=@table AND p.journal_tracking_begin_version=@begin AND p.journal_table_object_id=@table
       AND CHANGE_TRACKING_CURRENT_VERSION()>=@floor)
 THROW 51000,'Exact nonce-owned LocalDB generation or floor mismatch',1;
'@}else{@'
IF CONVERT(varbinary(512),@@SERVERNAME)<>CONVERT(varbinary(512),@server)
 OR CONVERT(int,SERVERPROPERTY('IsLocalDB'))<>0
 OR NOT EXISTS(SELECT 1 FROM dbo.gmc_write_runtime r JOIN dbo.gmc_write_protocol p ON p.id=r.id AND p.epoch=r.epoch
   WHERE r.id=1 AND r.contract_version IN (1,2) AND p.protocol_version=2 AND p.epoch=@epoch
    AND DATALENGTH(r.deployment_id)=64 AND CONVERT(varbinary(64),r.deployment_id)=CONVERT(varbinary(64),@nonce)
    AND DATALENGTH(r.database_name)=DATALENGTH(DB_NAME())
    AND CONVERT(varbinary(256),r.database_name)=CONVERT(varbinary(256),DB_NAME())
    AND DATALENGTH(r.server_name)=DATALENGTH(@@SERVERNAME)
    AND CONVERT(varbinary(512),r.server_name)=CONVERT(varbinary(512),@@SERVERNAME))
 THROW 51000,'Exact runtime deployment mismatch',1;
'@}
        $counts=@'
DECLARE @journal bigint=(SELECT COUNT_BIG(*) FROM dbo.gmc_write_operations);
IF @journal<>@expected THROW 51000,'Fixture journal mismatch',1;
SELECT DB_ID() AS dbid,p.journal_tracking_begin_version AS tracking_begin,p.journal_table_object_id AS journal_table,
 CHANGE_TRACKING_CURRENT_VERSION() AS [checkpoint],@journal AS journal_rows,counts.physical_rows,counts.visible_roots
FROM dbo.gmc_write_protocol p CROSS APPLY (
 SELECT COUNT_BIG(*) AS physical_rows,
    COALESCE(SUM(CONVERT(bigint,CASE WHEN pos.parent_id IS NULL AND ISNULL(pos.out_of_kp,0)=0 THEN 1 ELSE 0 END)),0) AS visible_roots
 FROM dbo.positions pos JOIN dbo.systems sy ON sy.id=pos.system_id WHERE sy.contract_id=@document
) counts WHERE p.id=1;
'@
        $cmd.CommandText=$common+"`n"+$identity+"`n"+$counts
        if($local){
            Add-Parameter $cmd '@begin' BigInt $TrackingBeginVersion;Add-Parameter $cmd '@table' Int $JournalTableId
            Add-Parameter $cmd '@floor' BigInt $CheckpointFloor
        }else{Add-Parameter $cmd '@server' NVarChar $config.Server 128}
        Add-Parameter $cmd '@db' NVarChar $db 128
        Add-Parameter $cmd '@guid' UniqueIdentifier $guid;Add-Parameter $cmd '@epoch' UniqueIdentifier $Epoch
        Add-Parameter $cmd '@nonce' NVarChar $ownerNonce 40;Add-Parameter $cmd '@document' Int $Document;Add-Parameter $cmd '@expected' BigInt $ExpectedJournalRows
        $reader=$cmd.ExecuteReader()
        if(!$reader.Read()){throw 'Missing exact preflight'}
        $entry=[ordered]@{}
        for($i=0;$i -lt $reader.FieldCount;$i++){
            if($reader.IsDBNull($i)){throw 'Invalid preflight identity'}
            $entry[$reader.GetName($i)]=$reader.GetValue($i)
        }
        if($reader.Read() -or $reader.NextResult()){throw 'Ambiguous preflight identity'}
        $reader.Close();$reader=$null
        if($entry.dbid -lt 5){throw 'System database refused'}
        $tx.Commit()
        return $entry
    }finally{
        if($null -ne $reader){$reader.Dispose()}
        $cmd.Dispose();$tx.Dispose()
    }
}
function Write-Record($Record){$writer.WriteLine(($Record|ConvertTo-Json -Compress -Depth 10))}
function Fetch-Plan([byte[]]$Handle,[int]$Start,[int]$End,[string]$Hash){
    if($null -eq $Handle -or $Handle.Length -eq 0){return @{available=$false;reason='no_plan_handle'}}
    $cmd=$conn.CreateCommand();$cmd.CommandTimeout=2
    try{
        $cmd.CommandText=@'
IF EXISTS(SELECT 1 FROM sys.dm_exec_plan_attributes(@plan) WHERE attribute=N'dbid' AND CONVERT(int,value)=DB_ID())
 SELECT query_plan FROM sys.dm_exec_text_query_plan(@plan,@start,@end);
'@
        Add-Parameter $cmd '@plan' VarBinary $Handle 64;Add-Parameter $cmd '@start' Int $Start;Add-Parameter $cmd '@end' Int $End
        $xml=$cmd.ExecuteScalar()
        if($xml -isnot [string]){$xml=$null}
        return Plan-Evidence $xml $Hash $Document
    }catch{return @{available=$false;reason='exact_plan_lookup_failed'}}
    finally{$cmd.Dispose()}
}
# Optional, exact-fixture post-window evidence when a fast query never appeared
# in the live DMV. Nothing in this probe changes plan/cache/server settings.
# Return only classifications and metrics: unknown text never leaves SQL Server.
# These are per-plan *last* statistics, not PID-attributed per-event samples.
function Write-GraphCacheEvidence([datetime]$Since){
    $cmd=$conn.CreateCommand();$cmd.CommandTimeout=5;$reader=$null
    $hits=New-Object 'System.Collections.Generic.List[object]'
    try{
        $cmd.CommandText=@"
SELECT TOP(33) chosen.route,qs.statement_start_offset,qs.statement_end_offset,qs.query_hash,qs.query_plan_hash,
 qs.execution_count,qs.last_rows,qs.last_elapsed_time,qs.last_logical_reads,qs.last_grant_kb,qs.last_used_grant_kb,qs.plan_handle,qs.last_worker_time
FROM sys.dm_exec_query_stats qs CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) t
 CROSS APPLY (VALUES (SUBSTRING(t.text COLLATE Latin1_General_100_BIN2,qs.statement_start_offset/2+1,
   CASE WHEN qs.statement_end_offset>=qs.statement_start_offset AND qs.statement_end_offset-qs.statement_start_offset<8192
     THEN (qs.statement_end_offset-qs.statement_start_offset)/2+1 ELSE 0 END))) fragment(statement_text)
 CROSS APPLY (VALUES (LTRIM(RTRIM(REPLACE(REPLACE(REPLACE(fragment.statement_text,CHAR(13),' '),CHAR(10),' '),CHAR(9),' '))))) clean(s)
 CROSS APPLY (VALUES (REPLACE(REPLACE(REPLACE(REPLACE(clean.s,'  ',' '),'  ',' '),'  ',' '),'  ',' '))) normal(s)
 CROSS APPLY (VALUES (CASE WHEN normal.s IN (@full,@full+';') THEN 'financial.positions.full'
   WHEN normal.s IN (@small,@small+';') THEN 'financial.positions.small'
   WHEN normal.s IN (@ids,@ids+';') THEN 'financial.positions.small.ids'
   WHEN normal.s IN (@boundedIds,@boundedIds+';') THEN 'financial.positions.bounded.ids'
   WHEN normal.s IN (@smrOld,@smrOld+';') THEN 'smr.roots.original'
   WHEN normal.s IN (@smrKeys,@smrKeys+';') THEN 'smr.roots.keys'
   WHEN normal.s IN (@smrFetch,@smrFetch+';') THEN 'smr.roots.ordered'
   WHEN normal.s IN (@openingOld,@openingOld+';') THEN 'opening.original'
   WHEN normal.s IN (@openingOwner,@openingOwner+';') THEN 'opening.owner'
   WHEN normal.s IN (@openingFetch,@openingFetch+';') THEN 'opening.rows'
   WHEN normal.s IN (@openingRootKeys,@openingRootKeys+';') THEN 'opening.root.keys'
   WHEN normal.s IN (@openingEmpty,@openingEmpty+';') THEN 'opening.empty'
   WHEN normal.s IN (@openingIncoming,@openingIncoming+';') THEN 'opening.incoming'
   WHEN normal.s IN (@openingKeyed,@openingKeyed+';') THEN 'opening.keyed.previous'
   WHEN normal.s IN (@openingEligibleKeys,@openingEligibleKeys+';') THEN 'opening.eligible.keys'
   WHEN normal.s IN (@openingDisplayKeys,@openingDisplayKeys+';') THEN 'opening.display.keys'
   WHEN normal.s IN (@openingOwnerFields,@openingOwnerFields+';') THEN 'opening.owner.fields'
   WHEN normal.s IN (@openingOrdered,@openingOrdered+';') THEN 'opening.keyed'
   WHEN normal.s IN (@oldNative,@oldNative+';',@oldIdentity,@oldIdentity+';') THEN 'estimate.positions'
   WHEN normal.s IN (@keyed,@keyed+';') THEN 'estimate.positions.keys'
   WHEN normal.s IN (@newNative,@newNative+';',@newIdentity,@newIdentity+';') THEN 'estimate.positions.ordered' END)) chosen(route)
WHERE qs.last_execution_time>=@since AND chosen.route IS NOT NULL AND qs.statement_start_offset>=0
 AND EXISTS(SELECT 1 FROM sys.dm_exec_plan_attributes(qs.plan_handle) WHERE attribute='dbid' AND CONVERT(int,value)=DB_ID())
 AND ((chosen.route LIKE 'financial.%' AND CHARINDEX(@identityMarker,t.text COLLATE Latin1_General_100_BIN2)>0
   AND CHARINDEX(N'DECLARE @owner bigint=@id;',t.text COLLATE Latin1_General_100_BIN2)>0
   AND CHARINDEX(N'DECLARE @owners TABLE(id BIGINT PRIMARY KEY);',t.text COLLATE Latin1_General_100_BIN2)>0)
  OR (chosen.route LIKE 'smr.%' AND CHARINDEX(N'SELECT c.smr_mode,c.locked,c.stage_of,c.smr_amount,c.object_id,',t.text COLLATE Latin1_General_100_BIN2)>0
    AND CHARINDEX(N'WHERE sy.contract_id=@id AND p.parent_id IS NULL AND p.out_of_kp=0;',t.text COLLATE Latin1_General_100_BIN2)>0)
  OR (chosen.route LIKE 'opening.%' AND CHARINDEX(@openingPrefix,t.text COLLATE Latin1_General_100_BIN2)=1
   AND (chosen.route='opening.original' OR CHARINDEX(@openingDeclare,t.text COLLATE Latin1_General_100_BIN2)>0))
  OR (chosen.route LIKE 'estimate.%' AND CHARINDEX(N'SELECT [key], rules FROM tags;',t.text COLLATE Latin1_General_100_BIN2)>0
   AND CHARINDEX(N'FROM systems WHERE contract_id = @id ORDER BY "order", id;',t.text COLLATE Latin1_General_100_BIN2)>0))
ORDER BY qs.last_execution_time DESC;
"@
        Add-Parameter $cmd '@since' DateTime $Since
        Add-Parameter $cmd '@full' NVarChar $fullGraph 512
        Add-Parameter $cmd '@small' NVarChar $smallGraph 512
        Add-Parameter $cmd '@ids' NVarChar ('INSERT INTO @smallGraphPositions (id) '+$smallIds) 512
        Add-Parameter $cmd '@boundedIds' NVarChar $boundedGraphKeys 512
        Add-Parameter $cmd '@smrOld' NVarChar $smrOriginal 512
        Add-Parameter $cmd '@smrKeys' NVarChar $smrKeys 512
        Add-Parameter $cmd '@smrFetch' NVarChar $smrFetch 512
        Add-Parameter $cmd '@openingOld' NVarChar $openingOriginal 4096
        Add-Parameter $cmd '@openingOwner' NVarChar $openingInsert 4096
        Add-Parameter $cmd '@openingFetch' NVarChar $openingRows 4096
        Add-Parameter $cmd '@openingRootKeys' NVarChar $openingRootKeys 4096
        Add-Parameter $cmd '@openingEmpty' NVarChar $openingEmpty 4096
        Add-Parameter $cmd '@openingIncoming' NVarChar $openingIncoming 4096
        Add-Parameter $cmd '@openingKeyed' NVarChar $openingKeyed 4096
        Add-Parameter $cmd '@openingEligibleKeys' NVarChar $openingEligibleKeys 4096
        Add-Parameter $cmd '@openingDisplayKeys' NVarChar $openingDisplayKeys 4096
        Add-Parameter $cmd '@openingOwnerFields' NVarChar $openingOwnerFields 4096
        Add-Parameter $cmd '@openingOrdered' NVarChar $openingFetch 4096
        Add-Parameter $cmd '@openingPrefix' NVarChar $openingPrefix 80
        Add-Parameter $cmd '@openingDeclare' NVarChar $openingDeclare 200
        Add-Parameter $cmd '@oldNative' NVarChar ($estimateFields+$estimateNative+$estimateOld) 512
        Add-Parameter $cmd '@oldIdentity' NVarChar ($estimateFields+$estimateIdentity+$estimateOld) 512
        Add-Parameter $cmd '@keyed' NVarChar $estimateKeys 512
        Add-Parameter $cmd '@newNative' NVarChar ($estimateFields+$estimateNative+$estimateFetch) 512
        Add-Parameter $cmd '@newIdentity' NVarChar ($estimateFields+$estimateIdentity+$estimateFetch) 512
        # Specific to the Estimate cell identity batch (not SummaryPlan or the ordinary writer).
        Add-Parameter $cmd '@identityMarker' NVarChar "(r.kind=N'main' AND r.id=c.id AND r.base_contract_id IS NULL AND DATALENGTH(r.annex_number) BETWEEN 2 AND 400)" 200
        $reader=$cmd.ExecuteReader()
        while($reader.Read()){
            $hits.Add(@{kind='cached_statement';case=$Case;route=$reader.GetString(0);start_offset=$reader.GetInt32(1);end_offset=$reader.GetInt32(2);
                query_hash='0x'+[BitConverter]::ToString([byte[]]$reader.GetValue(3)).Replace('-','');
                plan_hash='0x'+[BitConverter]::ToString([byte[]]$reader.GetValue(4)).Replace('-','');
                lifetimeExecutions=$reader.GetInt64(5);lastRows=$reader.GetInt64(6);lastElapsedUs=$reader.GetInt64(7);
                lastLogicalReads=$reader.GetInt64(8);lastGrantKB=$reader.GetInt64(9);lastUsedGrantKB=$reader.GetInt64(10);
                lastCpuUs=$reader.GetInt64(12);handle=[byte[]]$reader.GetValue(11)})
        }
        $reader.Close();$reader=$null
        if($hits.Count -gt 32){Write-Record @{kind='cached_statement_status';status='too_many_plans';case=$Case};return}
        foreach($hit in $hits){
            $handle=$hit.handle;$hit.Remove('handle');$hit['evidence']=Fetch-Plan $handle $hit.start_offset $hit.end_offset $hit.query_hash
            Write-Record $hit
        }
        Write-Record @{kind='cached_statement_status';status=if($hits.Count){'observed'}else{'not_found'};count=$hits.Count;case=$Case}
    }catch{Write-Record @{kind='cached_statement_status';status='unavailable';case=$Case}}
    finally{if($null -ne $reader){$reader.Dispose()};$cmd.Dispose()}
}
# Optional post-window differential on this same guarded LocalDB connection. Compare
# each typed native cell (including NULL, UTF-16 strings and raw FLOAT bits) by result
# ordinal, including row order. No native value, SQL text or checksum leaves the process.
function Compare-NativeRows([ValidateSet('estimate','smr','graph','opening')][string]$Mode,[long]$ExpectedRows){
    if(!$local -or $ExpectedRows -lt 0 -or $ExpectedRows -gt 10000){throw 'Unsupported parity fixture size'}
    $tx=$conn.BeginTransaction([System.Data.IsolationLevel]::Snapshot)
    $cmd=$conn.CreateCommand();$cmd.Transaction=$tx;$cmd.CommandTimeout=120;$r=$null
    try{
        $ownerCount=$null
        if($Mode -eq 'estimate'){
            $kind='native_position_parity';$fields=$estimateFields+$estimateIdentity
            $cmd.CommandText=$fields+$estimateOld+';'+$estimateDeclare+';'+$estimateKeys+';'+$fields+$estimateFetch
            Add-Parameter $cmd '@id' Int $Document
        }elseif($Mode -eq 'smr'){
            $kind='smr_root_parity'
            # SqlFeedSnapshot.MaxLargeRows+1, SqlWriteBinaryCodec.MaxTextLength*2.
            Add-Parameter $cmd '@rootLimit' Int 2501;Add-Parameter $cmd '@formulaByteLimit' Int 2000000
            Add-Parameter $cmd '@id' BigInt $Document
            if($ExpectedRows -gt 2501){$ExpectedRows=2501}
            $cmd.CommandText=$smrOriginal+';'+$smrDeclare+';'+$smrKeys+';'+$smrFetch
        }elseif($Mode -eq 'opening'){
            $kind='estimate_opening_projection_parity'
            Add-Parameter $cmd '@contract' BigInt $Document
            Add-Parameter $cmd '@mask' Int 31 # EstimateDraftFields (Note|FormulaNumeric)
            Add-Parameter $cmd '@rootLimit' Int ([int]$ExpectedRows+1)
            # Same request / Snapshot / owner. The request deltas include the counter
            # SELECT overhead, not attributed statement totals. Cache evidence above
            # is collected BEFORE running this differential and stays uncontaminated.
            $counter=' FROM sys.dm_exec_requests WHERE session_id=@@SPID AND request_id=CURRENT_REQUEST_ID();'
            $before='DECLARE @r0 bigint,@c0 bigint,@r1 bigint,@c1 bigint;SELECT @r0=logical_reads,@c0=cpu_time'+$counter
            $middle='SELECT @r1=logical_reads,@c1=cpu_time'+$counter
            $after='SELECT @r1-@r0,@c1-@c0,logical_reads-@r1,cpu_time-@c1'+$counter
            $cmd.CommandText=$before+$openingOriginal+';'+$middle+$openingNew+$after
        }else{
            $kind='financial_graph_position_parity';Add-Parameter $cmd '@id' BigInt $Document
            # Same @owners as SqlLinkedFinancialGraph.BatchSql, including all physical stages.
            $sources='DECLARE @owner bigint=@id;DECLARE @owners TABLE(id BIGINT PRIMARY KEY);INSERT @owners SELECT id FROM dbo.contracts WHERE id=@owner OR stage_of=@owner;'
            $size='SELECT COUNT_BIG(*),(SELECT COUNT(*) FROM @owners) FROM dbo.positions p JOIN dbo.systems s ON s.id=p.system_id JOIN @owners o ON o.id=s.contract_id;'
            $new='DECLARE @smallGraphPositions TABLE (id bigint NOT NULL PRIMARY KEY CLUSTERED);'+$boundedGraphKeys+';IF @@ROWCOUNT<4097 BEGIN '+$smallGraph+';END ELSE BEGIN '+$fullGraph+';END;'
            $cmd.CommandText=$sources+$size+$fullGraph+';'+$new
        }
        $r=$cmd.ExecuteReader()
        if($Mode -eq 'graph'){
            if(!$r.Read() -or $r.FieldCount -ne 2){throw 'Missing graph membership count'}
            $ExpectedRows=$r.GetInt64(0);$ownerCount=$r.GetInt32(1)
            if($ExpectedRows -lt 0 -or $ExpectedRows -gt 10000 -or $ownerCount -lt 1 -or $r.Read() -or !$r.NextResult()){throw 'Unsupported graph parity fixture'}
        }
        $original=New-Object 'System.Collections.Generic.List[object[]]'
        $shape=@(for($i=0;$i -lt $r.FieldCount;$i++){$r.GetName($i)+'|'+$r.GetDataTypeName($i)})
        if(($Mode -eq 'estimate' -and ($shape.Count -ne 20 -or $r.GetName(18) -cne 'stage_src' -or $r.GetName(19) -cne 'identity_catalog_item_id')) -or
           ($Mode -eq 'smr' -and ($shape.Count -ne 8 -or $r.GetName(4) -cne 'id' -or $r.GetDataTypeName(7) -cne 'bit')) -or
           ($Mode -eq 'opening' -and ($shape.Count -ne 25 -or $r.GetName(0) -cne 'epoch' -or $r.GetName(10) -cne 'id' -or $r.GetName(24) -cne 'id')) -or
           ($Mode -eq 'graph' -and ($shape.Count -ne 14 -or $r.GetName(0) -cne 'id' -or $r.GetName(13) -cne 'work_cost'))){throw 'Invalid native columns'}
        [long]$bytes=0
        while($r.Read()){
            if($original.Count -ge $ExpectedRows){throw 'Original row count overflow'}
            $row=New-Object 'object[]' $shape.Count
            [void]$r.GetValues($row)
            foreach($v in $row){if($v -is [string]){$bytes+=2L*$v.Length}}
            if($bytes -gt 64MB){throw 'Parity fixture text budget exceeded'}
            $original.Add($row)
        }
        # Opening eligibility may intentionally refuse every root (linked owner,
        # signed/archived document) or only some roots. Compare the exact returned
        # set, not a coerced visible-root count. The visible count still bounds it.
        if(($Mode -ne 'opening' -and $original.Count -ne $ExpectedRows) -or !$r.NextResult() -or $r.FieldCount -ne $shape.Count){throw 'Invalid result sets'}
        for($i=0;$i -lt $shape.Count;$i++){
            if(![string]::Equals($shape[$i],($r.GetName($i)+'|'+$r.GetDataTypeName($i)),[StringComparison]::Ordinal)){throw 'Native shape differs'}
        }
        $index=0
        while($r.Read()){
            if($index -ge $original.Count){throw 'Extra native row'}
            $row=$original[$index]
            for($i=0;$i -lt $row.Length;$i++){
                $old=$row[$i];$new=$r.GetValue($i)
                $same=$old.GetType() -eq $new.GetType() -and $old.Equals($new)
                if($same -and $old -is [double]){$same=[BitConverter]::DoubleToInt64Bits($old) -eq [BitConverter]::DoubleToInt64Bits($new)}
                if(!$same){throw 'Native cell or ordinal differs'}
            }
            $index++
        }
        $deltas=$null
        if($Mode -eq 'opening'){
            if(!$r.NextResult() -or $r.FieldCount -ne 4 -or !$r.Read()){throw 'Missing request counter deltas'}
            $deltas=@([long]$r.GetValue(0),[long]$r.GetValue(1),[long]$r.GetValue(2),[long]$r.GetValue(3))
            if($r.Read() -or @($deltas|Where-Object {$_ -lt 0}).Count){throw 'Invalid request counter deltas'}
        }
        if($index -ne $original.Count -or $r.NextResult()){throw 'Native terminal result differs'}
        $r.Close();$r=$null;$tx.Commit()
        $record=@{kind=$kind;case=$Case;rows=$index;columns=$shape.Count;cells=([long]$index*$shape.Count);sameSnapshot=$true;ordered=$true;result='PASS'}
        if($null -ne $deltas){$record['requestDeltas']=@{oldReads=$deltas[0];oldCpuMs=$deltas[1];newReads=$deltas[2];newCpuMs=$deltas[3]}}
        if($Mode -eq 'graph'){$record['owners']=$ownerCount;$record['boundedKeyPath']=($index -lt 4097)}
        return $record
    }finally{if($null -ne $r){$r.Dispose()};$cmd.Dispose();$tx.Dispose()}
}
$writer=$null;$poll=$null;$stageName='connect'
try{
    $conn.Open()
    $stageName='preflight'
    $before=Read-Preflight
    $cacheSince=$null
    if($local -and $ReadGraphPlanCache){$clock=$conn.CreateCommand();try{$clock.CommandText='SELECT GETDATE()';$clock.CommandTimeout=3;$cacheSince=$clock.ExecuteScalar()}catch{}finally{$clock.Dispose()}}
    $stageName='output'
    # New file only. Never replace prior evidence or emit a connection string.
    $file=[IO.File]::Open($OutFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    $writer=New-Object IO.StreamWriter($file,(New-Object Text.UTF8Encoding($false)))
    $writer.AutoFlush=$true
    Write-Record @{kind='start';case=$Case;fixtureMode=if($local){'owned_localdb'}else{'runtime_copy'};utc=[DateTime]::UtcNow.ToString('O');identity=$before;sampleIntervalMs=$PollMilliseconds;appProcessFilter=$AppProcessId}
    $poll=$conn.CreateCommand();$poll.CommandTimeout=3
    $poll.CommandText=@'
SELECT r.session_id,r.request_id,s.host_process_id AS app_pid,r.wait_type,r.wait_time AS wait_ms,
 r.total_elapsed_time AS elapsed_ms,r.cpu_time AS cpu_ms,r.logical_reads,r.blocking_session_id AS blocker,
 r.statement_start_offset AS start_offset,r.statement_end_offset AS end_offset,
 r.query_hash,r.query_plan_hash,r.plan_handle,
 g.requested_memory_kb,g.required_memory_kb,g.granted_memory_kb,g.used_memory_kb,g.max_used_memory_kb,g.ideal_memory_kb,
 q.text AS batch_text
FROM sys.dm_exec_requests r
 JOIN sys.dm_exec_sessions s ON s.session_id=r.session_id
 LEFT JOIN sys.dm_exec_query_memory_grants g ON g.session_id=r.session_id AND g.request_id=r.request_id
 OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) q
WHERE r.database_id=DB_ID() AND r.session_id<>@@SPID AND s.is_user_process=1
 AND (@pid=0 OR s.host_process_id=@pid)
 AND (g.requested_memory_kb IS NOT NULL OR r.wait_type LIKE N'RESOURCE_SEMAPHORE%');
'@
    Add-Parameter $poll '@pid' Int $AppProcessId
    $stageName='sample'
    $seen=@{};$polls=0;$rows=0;$errors=0
    $timer=[Diagnostics.Stopwatch]::StartNew()
    Write-Host ('READY case='+$Case+' checkpoint='+$before.checkpoint+' roots='+$before.visible_roots+' journal='+$before.journal_rows)
    while($timer.Elapsed.TotalSeconds -lt $Seconds){
        $packet=New-Object 'System.Collections.Generic.List[object]';$reader=$null
        try{
            $reader=$poll.ExecuteReader()
            while($reader.Read()){
                $data=[ordered]@{}
                for($i=0;$i -lt $reader.FieldCount;$i++){
                    $data[$reader.GetName($i)]=if($reader.IsDBNull($i)){$null}else{$reader.GetValue($i)}
                }
                $packet.Add($data)
            }
        }catch{$errors++;Write-Record @{kind='poll_error';utc=[DateTime]::UtcNow.ToString('O');error='read_failed'}}
        finally{if($null -ne $reader){$reader.Dispose()}}
        foreach($sample in $packet){
            $rows++
            $route=Resolve-Statement $sample.batch_text $sample.start_offset $sample.end_offset
            $hash=if($null -eq $sample.query_hash){'none'}else{'0x'+[BitConverter]::ToString([byte[]]$sample.query_hash).Replace('-','')}
            $planHash=if($null -eq $sample.query_plan_hash){'none'}else{'0x'+[BitConverter]::ToString([byte[]]$sample.query_plan_hash).Replace('-','')}
            $handle=$sample.plan_handle
            $key=if($null -eq $handle){'none'}else{[BitConverter]::ToString([byte[]]$handle)}
            $key+='/'+$sample.start_offset+'/'+$sample.end_offset+'/'+$hash
            $sample.Remove('batch_text');$sample.Remove('plan_handle');$sample.Remove('query_hash');$sample.Remove('query_plan_hash')
            $sample['kind']='sample';$sample['utc']=[DateTime]::UtcNow.ToString('O');$sample['case']=$Case
            $sample['query_hash']=$hash;$sample['plan_hash']=$planHash;$sample['route']=$route.name;$sample['active_statement_template']=$route.statement;$sample['statement_chars']=$route.chars
            # Emit the live waiting evidence before a transient plan can vanish.
            Write-Record $sample
            if(!$seen.ContainsKey($key) -or $seen[$key] -eq 1){
                $evidence=Fetch-Plan $handle $sample.start_offset $sample.end_offset $hash
                $seen[$key]=if($evidence.available){2}elseif(!$seen.ContainsKey($key)){1}else{2}
                Write-Record @{kind='plan';utc=[DateTime]::UtcNow.ToString('O');case=$Case;query_hash=$hash;plan_hash=$planHash;route=$route.name;
                    start_offset=$sample.start_offset;end_offset=$sample.end_offset;evidence=$evidence}
            }
        }
        $polls++;Start-Sleep -Milliseconds $PollMilliseconds
    }
    $stageName='final-preflight'
    $after=Read-Preflight
    $unchanged=($before|ConvertTo-Json -Compress) -ceq ($after|ConvertTo-Json -Compress)
    if($local -and $ReadGraphPlanCache -and $unchanged){if($cacheSince -is [datetime]){Write-GraphCacheEvidence $cacheSince}else{Write-Record @{kind='cached_statement_status';status='clock_unavailable';case=$Case}}}
    foreach($mode in 'estimate','smr','graph','opening'){
        if(!$local -or !$unchanged -or ($mode -eq 'estimate' -and !$CompareEstimatePositions) -or
            ($mode -eq 'smr' -and !$CompareSmrRootEvidence) -or ($mode -eq 'graph' -and !$CompareFinancialGraphPositions) -or
            ($mode -eq 'opening' -and !$CompareEstimateOpeningProjection)){continue}
        $stageName=$mode+'-native-parity'
        $count=if($mode -in 'smr','opening'){$before.visible_roots}else{$before.physical_rows}
        $parity=Compare-NativeRows $mode $count
        $after=Read-Preflight
        $unchanged=($before|ConvertTo-Json -Compress) -ceq ($after|ConvertTo-Json -Compress)
        if($unchanged){Write-Record $parity}
    }
    Write-Record @{kind='end';utc=[DateTime]::UtcNow.ToString('O');case=$Case;identity=$after;checkpointUnchanged=$unchanged;polls=$polls;grantSamples=$rows;pollErrors=$errors}
    if(!$unchanged){throw 'Fixture checkpoint changed; separate this run from read-only observations'}
    if($rows -eq 0){Write-Host 'NO_GRANT_SAMPLES (not proof of no grants)'}else{Write-Host ('DONE grantSamples='+$rows+' pollErrors='+$errors+' checkpointUnchanged=true')}
}catch{
    $failure=$_.Exception
    $sqlNumber=$null
    while($null -ne $failure){
        if($failure -is [System.Data.SqlClient.SqlException]){$sqlNumber=$failure.Number;break}
        $failure=$failure.InnerException
    }
    # A provider exception may contain database data or supplied command text.
    # Report only the bounded stage and SQL error number, not its raw message.
    throw ('Observer stopped at '+$stageName+'; SQL number='+$sqlNumber+'; no raw SQL retained')
}finally{
    if($null -ne $poll){$poll.Dispose()}
    if($null -ne $writer){$writer.Dispose()}
    $conn.Dispose()
}
