"""Export BUG-F61 lab evidence without credentials, host backups or ETLX caches.

Run with lab root and destination directory. Originals remain untouched.
Known local runner passwords are read only in memory. Never print their values.
"""
import hashlib
import io
import json
import pathlib
import re
import sys
import zipfile

lab, target = map(pathlib.Path, sys.argv[1:3])
target.mkdir(parents=True, exist_ok=True)
secrets = []
for path in [lab/'Private/runner-password.txt', lab/'Laptop/runner-password.txt']:
    if path.exists():
        value = path.read_text(encoding='utf-8-sig').strip()
        if value:
            secrets.append(value)
excluded = []
entries = []
redactions = []
text_ext = {'.json', '.jsonl', '.csv', '.log', '.txt', '.md', '.cs', '.csproj',
            '.xaml', '.patch', '.ps1', '.py', '.sql', '.before', '.after'}

def sha(data):
    return hashlib.sha256(data).hexdigest().upper()

def clean(data, name):
    if name.lower().endswith('.zip'):
        result = io.BytesIO()
        with zipfile.ZipFile(io.BytesIO(data)) as source, zipfile.ZipFile(result, 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as output:
            for item in source.infolist():
                if item.is_dir():
                    continue
                child = name+'!/'+item.filename
                if excluded_name(item.filename):
                    excluded.append({'path':child,'reason':'private/local settings or derived cache'})
                    continue
                payload = clean(source.read(item), child)
                if payload is not None:
                    output.writestr(item.filename, payload)
        return result.getvalue()
    is_binary = name.lower().endswith('.nettrace')
    if is_binary:
        if any(s.encode(enc) in data for s in secrets for enc in ['utf-8','utf-16-le']):
            excluded.append({'path': name, 'sha256': sha(data), 'reason':'raw binary contains a known credential; derived measurements retained'})
            return None
        return data
    try:
        encoding = 'utf-16' if data.startswith((b'\xff\xfe',b'\xfe\xff')) else 'utf-8-sig'
        text = data.decode(encoding)
    except UnicodeError:
        excluded.append({'path':name,'sha256':sha(data),'reason':'non-text local artifact'})
        return None
    original = text
    for secret in secrets:
        text = text.replace(secret, '[REDACTED]')
    # Actual SQL connection-string assignments only, not source variables/placeholders.
    text = re.sub(r'(?i)\b(password|pwd)\s*=\s*([^;\r\n]+)(?=;)',
                  lambda m: m.group(0) if any(x in m[2] for x in ['$', '{', '<', 'REDACTED', 'false', 'true']) else m[1]+'=[REDACTED]', text)
    if text != original:
        redactions.append(name)
        return text.encode('utf-8')
    return data

def excluded_name(name):
    p = pathlib.PurePosixPath(name.replace('\\','/'))
    lower = str(p).lower()
    return (any(x in lower for x in ['runner-password', 'runner-credential', 'hosts-before', 'hosts-original'])
            or p.suffix.lower() in {'.etlx','.bin','.bak'}
            or '.corrupt-' in lower or p.suffix.lower() not in text_ext | {'.nettrace','.zip'})

with zipfile.ZipFile(target/'BUG-F61-lab-results.zip', 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
    for path in sorted((lab/'Results').rglob('*')):
        if not path.is_file():
            continue
        name = path.relative_to(lab).as_posix()
        data = path.read_bytes()
        if excluded_name(name):
            excluded.append({'path':name,'sha256':sha(data),'bytes':len(data),'reason':'private/local settings or derived cache'})
            continue
        payload = clean(data, name)
        if payload is None:
            continue
        archive.writestr(name, payload)
        entries.append({'path':name,'originalSha256':sha(data),'publishedSha256':sha(payload),'bytes':len(payload)})
manifest = {'scope':'All lab Results, including negative experiments; no binaries/runtime/credentials/host backups/derived ETLX caches',
            'entries': entries, 'excluded':excluded, 'redactedPaths':redactions}
(target/'manifest.json').write_text(json.dumps(manifest,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
print(json.dumps({'publishedFiles':len(entries),'excludedArtifacts':len(excluded),'redactedFiles':len(redactions),
                  'archiveBytes':(target/'BUG-F61-lab-results.zip').stat().st_size}))
