SELECT TOP (@rootLimit) pm.epoch,p.system_id,c.object_id,p.name,p.unit,p.catalog_item_id,CASE WHEN (@mask & 1)<>0 THEN p.note END,c.name,sy.name,c.form,p.id,CASE WHEN (@mask & 2)<>0 THEN p.purchase_price END
,CASE WHEN (@mask & 4)<>0 THEN p.qty END
,CASE WHEN (@mask & 8)<>0 THEN p.price END
,CASE WHEN (@mask & 16)<>0 THEN p.work_price END
,CASE WHEN (@mask & 30)<>0 THEN p.formulas END,@mask
,CASE WHEN (@mask & 32)<>0 THEN p.work_cost END
,CASE WHEN (@mask & 64)<>0 THEN p.work_sell END,p.area_manual,p.extra_json,p.cost_color,p.basis,(SELECT t.rules FROM dbo.tags t WHERE t.[key]=c.form),p.id FROM dbo.positions p JOIN dbo.systems sy ON sy.id=p.system_id
JOIN dbo.contracts c ON c.id=sy.contract_id JOIN dbo.objects o ON o.id=c.object_id
CROSS JOIN dbo.gmc_write_protocol pm
WHERE c.id=@contract AND pm.id=1 AND pm.protocol_version=2
  AND (EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'schema_version' AND [value]=N'32' AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'32')) AND EXISTS(SELECT 1 FROM dbo.meta WHERE [key]=N'agr10_schema_manifest' AND [value]=N'AGR10-expand-1' AND CONVERT(nvarchar(max),[value]) COLLATE Latin1_General_100_BIN2=N'AGR10-expand-1' AND DATALENGTH(CONVERT(nvarchar(max),[value]))=DATALENGTH(N'AGR10-expand-1'))) AND c.agreement_id IS NULL AND DATALENGTH(c.annex_number)=0 AND NOT EXISTS(SELECT 1 FROM dbo.agreement_migration_links ml WHERE ml.document_id=c.id)   AND c.kind=N'kp' AND c.stage_of IS NULL AND c.base_contract_id IS NULL
  AND c.company_id IS NULL AND c.form IN (N'',N'kp')
  AND ((@mask & 93)=0 OR c.locked=0) AND ISNULL(p.out_of_kp,0)=0 AND ISNULL(c.stage_rest,0)=0 AND o.archived=0 AND NOT EXISTS(SELECT 1 FROM dbo.meta km WHERE km.[key]=N'gmc_kp_archived:'+CONVERT(nvarchar(32),c.id) AND km.[value] IS NOT NULL)   AND p.parent_id IS NULL AND p.stage_src IS NULL
  AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.stage_of=c.id) AND NOT EXISTS(SELECT 1 FROM dbo.contracts d WHERE d.base_contract_id=c.id)
  AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.parent_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.positions ch WHERE ch.stage_src=p.id)
  AND NOT EXISTS(SELECT 1 FROM dbo.act_lines al WHERE al.position_id=p.id)
  AND NOT EXISTS(SELECT 1 FROM dbo.shipment_lines sl WHERE sl.position_id=p.id)
  AND NOT EXISTS(SELECT 1 FROM dbo.movements m WHERE m.position_id=p.id) AND NOT EXISTS(SELECT 1 FROM dbo.procurement pr WHERE pr.position_id=p.id) ORDER BY p.id;
