"""One-time out-of-band pin pairing; existing owner grants only, never claims authority."""
from __future__ import annotations

import base64
from collections import deque
from contextlib import contextmanager
import hashlib
import hmac
import http.client
import json
import os
from pathlib import Path
import re
import secrets
import ssl
import stat
import subprocess
import threading
import time
import uuid
from urllib.parse import urlsplit

import claims as protocol
import plan

PREFIX="GMCFORGE1."
ROUTE="/v1/enroll"
MAX_CODE=2048
MAX_REQUEST=4096
MAX_RESPONSE=65536
MAX_ATTEMPTS=5
MAX_PAIR_ROWS=2048
HEX64=re.compile(r"[a-f0-9]{64}\Z")
FIELDS={"endpoint","repoSha","owner","fingerprint","pairId","secret","expires"}


def require(value,reason):
    if not value: plan.fail(reason)


def endpoint(value):
    require(isinstance(value,str) and 1<=len(value)<=300,"PAIR_HTTPS_ENDPOINT_REQUIRED")
    u=urlsplit(value)
    require(u.scheme=="https" and u.hostname and "@" not in u.netloc and not u.username and not u.password and not u.query and not u.fragment and u.path in ("","/"),"PAIR_HTTPS_ENDPOINT_REQUIRED")
    return u


def digest(text): return hashlib.sha256(text.encode("ascii")).hexdigest()


def grant_digest(grant):
    return digest(json.dumps([grant[0],sorted(grant[1])],ensure_ascii=True,separators=(",",":")))


def cert_pin(cert):
    with Path(cert).open("rb") as f: content=f.read(32769)
    require(len(content)<=32768,"PAIR_LEAF_CERT_TOO_LARGE")
    raw=content.decode("ascii")
    require(raw.count("-----BEGIN CERTIFICATE-----")==1 and "PRIVATE KEY" not in raw,"EXACT_LEAF_CERT_REQUIRED")
    return hashlib.sha256(ssl.PEM_cert_to_DER_cert(raw)).hexdigest()


def public_ca(path):
    with Path(path).open("rb") as f: content=f.read(32769)
    require(len(content)<=32768,"PAIR_CA_TOO_LARGE")
    value=content.decode("ascii")
    require(value.count("-----BEGIN CERTIFICATE-----")==1 and value.count("-----END CERTIFICATE-----")==1 and "PRIVATE KEY" not in value,"PAIR_SINGLE_PUBLIC_CA_REQUIRED")
    ssl.create_default_context(cadata=value)
    return value


def encode(data):
    value=PREFIX+base64.urlsafe_b64encode(json.dumps(data,ensure_ascii=True,separators=(",",":" )).encode()).decode().rstrip("=")
    require(len(value)<=MAX_CODE,"PAIR_CODE_TOO_LARGE")
    return value


def decode(code,sha,now=None):
    require(isinstance(code,str) and len(code)<=MAX_CODE and code.startswith(PREFIX),"INVALID_PAIR_CODE")
    raw=code[len(PREFIX):]; require(re.fullmatch(r"[A-Za-z0-9_-]+",raw),"INVALID_PAIR_CODE")
    decoded=base64.b64decode(raw+"="*((-len(raw))%4),altchars=b"-_",validate=True)
    data=protocol.read_json(decoded,MAX_CODE)
    require(set(data)==FIELDS and data.get("repoSha")==sha and plan.SHA.fullmatch(sha),"PAIR_BASE_SHA_MISMATCH")
    endpoint(data["endpoint"]);protocol.owner_key(data["owner"]);protocol.token(data["secret"])
    require(isinstance(data["fingerprint"],str) and HEX64.fullmatch(data["fingerprint"]) and isinstance(data["pairId"],str) and protocol.CLAIM_ID.fullmatch(data["pairId"]),"INVALID_PAIR_PIN_OR_ID")
    require(type(data["expires"]) is int and int(time.time() if now is None else now)<data["expires"],"PAIR_EXPIRED")
    return data


class Limiter:
    """Bounded per-peer and global enrollment request window; never used as identity."""
    def __init__(self):self.lock=threading.Lock();self.global_times=deque();self.peers={}
    def allow(self,peer,now=None):
        now=time.monotonic() if now is None else now
        with self.lock:
            cutoff=now-60
            while self.global_times and self.global_times[0]<=cutoff:self.global_times.popleft()
            for k,entries in list(self.peers.items()):
                while entries and entries[0]<=cutoff: entries.popleft()
                if not entries: del self.peers[k]
            if len(self.global_times)>=30 or (peer not in self.peers and len(self.peers)>=64):return False
            times=self.peers.setdefault(peer,deque())
            if len(times)>=6:return False
            times.append(now);self.global_times.append(now);return True


def issue(registry,owner,url,fingerprint,ttl=180,now=None):
    """Host-only, local ACL registry. No token minting or reissue during active owner claim."""
    endpoint(url);protocol.owner_key(owner)
    grant=registry.authorized.get(owner)
    require(grant is not None,"PAIR_OWNER_NOT_CONFIGURED")
    require(type(ttl) is int and 60<=ttl<=600,"PAIR_TTL_OUTSIDE_BOUND")
    require(isinstance(fingerprint,str) and HEX64.fullmatch(fingerprint),"PAIR_LEAF_PIN_REQUIRED")
    protocol.identity(registry.root,registry.sha)
    now=int(time.time() if now is None else now)
    pair_id=uuid.uuid4().hex;secret=secrets.token_urlsafe(32)
    db=registry.connect()
    try:
        db.execute("BEGIN IMMEDIATE")
        protocol.identity(registry.root,registry.sha)
        active=registry._active(db)
        require(not any(c["owner"]==owner for c in active),"PAIR_OWNER_HAS_ACTIVE_CLAIM")
        # Independent local registry metadata, not product DB and never claims DDL.
        db.execute("CREATE TABLE IF NOT EXISTS pairings (pair_id TEXT PRIMARY KEY, sha TEXT NOT NULL, owner TEXT NOT NULL, secret_hash TEXT NOT NULL, grant_hash TEXT NOT NULL, expires INTEGER NOT NULL, failed INTEGER NOT NULL, used INTEGER NOT NULL)")
        require(db.execute("SELECT COUNT(*) FROM pairings").fetchone()[0]<MAX_PAIR_ROWS,"PAIR_REGISTRY_CAPACITY_HOLD")
        require(db.execute("SELECT 1 FROM pairings WHERE sha=? AND owner=? AND used=0 AND failed<? AND expires>? LIMIT 1",(registry.sha,owner,MAX_ATTEMPTS,now)).fetchone() is None,"PAIR_OWNER_ALREADY_HAS_ACTIVE_CODE")
        db.execute("INSERT INTO pairings VALUES (?,?,?,?,?,?,0,0)",(pair_id,registry.sha,owner,digest(secret),grant_digest(grant),now+ttl))
        db.commit()
    finally:db.close()
    return encode({"endpoint":url,"repoSha":registry.sha,"owner":owner,"fingerprint":fingerprint,"pairId":pair_id,"secret":secret,"expires":now+ttl})


def pair_status(registry,owner,now=None):
    """Host-only metadata snapshot; never issue, consume or expose a pairing."""
    protocol.owner_key(owner)
    grant=registry.authorized.get(owner)
    require(grant is not None,"PAIR_OWNER_NOT_CONFIGURED")
    protocol.identity(registry.root,registry.sha)
    now=int(time.time() if now is None else now)
    require(registry.db.is_file(),"CLAIMS_REGISTRY_NOT_INITIALIZED")
    db=protocol.sqlite3.connect(registry.db.as_uri()+"?mode=ro",uri=True,timeout=10,isolation_level=None)
    try:
        db.execute("BEGIN")
        active=registry._active(db)
        result={"status":"NOT_ISSUED","repository":protocol.REPO_ID,"repoSha":registry.sha,
                "owner":owner,"advisoryOnly":True,"expiresAtEpoch":None,"secondsRemaining":0}
        if db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='pairings'").fetchone() is not None:
            # Bound even a corrupt registry. The normal issue path caps rows.
            require(db.execute("SELECT COUNT(*) FROM (SELECT 1 FROM pairings LIMIT ?)",(MAX_PAIR_ROWS+1,)).fetchone()[0]<=MAX_PAIR_ROWS,
                    "PAIR_REGISTRY_CAPACITY_HOLD")
            # rowid preserves insertion order; expiry order does not when TTLs differ.
            # The projection never selects pair_id, secret_hash or grant_hash.
            row=db.execute("""SELECT expires,failed,used,grant_hash=? AS current_grant,
                typeof(secret_hash)='text' AND length(secret_hash)=64 AND secret_hash NOT GLOB '*[^0-9a-f]*' AS secret_format,
                typeof(grant_hash)='text' AND length(grant_hash)=64 AND grant_hash NOT GLOB '*[^0-9a-f]*' AS grant_format
                FROM pairings WHERE sha=? AND owner=? ORDER BY rowid DESC LIMIT 1""",
                (grant_digest(grant),registry.sha,owner)).fetchone()
            if row is not None:
                expires,failed,used,current_grant,secret_format,grant_format=row
                require(type(expires) is int and expires>0 and type(failed) is int and 0<=failed<=MAX_ATTEMPTS and
                        type(used) is int and used in (0,1) and (used==0 or failed<MAX_ATTEMPTS) and
                        current_grant in (0,1) and secret_format==1 and grant_format==1,"PAIR_STATUS_METADATA_INVALID")
                ready=used==0 and failed<MAX_ATTEMPTS and expires>now
                active_codes=db.execute("SELECT COUNT(*) FROM pairings WHERE sha=? AND owner=? AND used=0 AND failed<? AND expires>?",
                                        (registry.sha,owner,MAX_ATTEMPTS,now)).fetchone()[0]
                require(active_codes==int(ready),"PAIR_STATUS_METADATA_INVALID")
                result["expiresAtEpoch"]=expires
                if used: result["status"]="USED"
                elif expires<=now: result["status"]="EXPIRED"
                else:
                    require(failed<MAX_ATTEMPTS,"PAIR_ATTEMPTS_EXHAUSTED")
                    require(current_grant==1,"PAIR_GRANT_CHANGED")
                    require(not any(c["owner"]==owner for c in active),"PAIR_OWNER_HAS_ACTIVE_CLAIM")
                    require(expires-now<=600,"PAIR_STATUS_TIME_UNCERTAIN")
                    result.update(status="READY",secondsRemaining=expires-now)
        protocol.identity(registry.root,registry.sha)
        return result
    finally:db.close()


def redeem(registry,raw,ca,now=None):
    """Atomic short-lived secret consumption. No claim writes, no arbitrary grant."""
    try:
        require(isinstance(raw,dict) and set(raw)=={"schemaVersion","repository","repoSha","owner","pairId","secret"} and type(raw.get("schemaVersion")) is int and raw["schemaVersion"]==1,"INVALID_PAIR_REQUEST")
        require(raw["repoSha"]==registry.sha and raw["repository"]==protocol.REPO_ID,"PAIR_BASE_SHA_MISMATCH")
        owner=protocol.owner_key(raw["owner"]);secret=protocol.token(raw["secret"])
        p=raw["pairId"];require(isinstance(p,str) and protocol.CLAIM_ID.fullmatch(p),"INVALID_PAIR_REQUEST")
        grant=registry.authorized.get(owner)
        require(grant is not None,"PAIR_INVALID_EXPIRED_OR_USED")
        protocol.identity(registry.root,registry.sha);now=int(time.time() if now is None else now)
        db=registry.connect()
        try:
            db.execute("BEGIN IMMEDIATE")
            protocol.identity(registry.root,registry.sha)
            active=registry._active(db)
            require(not any(c["owner"]==owner for c in active),"PAIR_OWNER_HAS_ACTIVE_CLAIM")
            if db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='pairings'").fetchone() is None:
                return protocol.hold("PAIR_INVALID_EXPIRED_OR_USED")
            row=db.execute("SELECT sha,owner,secret_hash,grant_hash,expires,failed,used FROM pairings WHERE pair_id=?",(p,)).fetchone()
            if not row:return protocol.hold("PAIR_INVALID_EXPIRED_OR_USED")
            pin,stored_owner,expected,grant_hash,expires,failed,used=row
            if (pin!=registry.sha or stored_owner!=owner or not isinstance(expected,str) or not HEX64.fullmatch(expected) or
                not isinstance(grant_hash,str) or not hmac.compare_digest(grant_hash,grant_digest(grant)) or
                type(expires) is not int or expires<=now or type(failed) is not int or not 0<=failed<MAX_ATTEMPTS or used!=0):
                return protocol.hold("PAIR_INVALID_EXPIRED_OR_USED")
            if not hmac.compare_digest(expected,digest(secret)):
                db.execute("UPDATE pairings SET failed=failed+1 WHERE pair_id=?",(p,));db.commit()
                return protocol.hold("PAIR_INVALID_EXPIRED_OR_USED")
            db.execute("UPDATE pairings SET used=1 WHERE pair_id=?",(p,));db.commit()
            return {"status":"ENROLLED","repository":protocol.REPO_ID,"repoSha":registry.sha,"owner":owner,
                    "auth":{"owner":owner,"token":grant[0]},"caPem":ca}
        finally:db.close()
    except plan.Refusal as exc:return protocol.hold(str(exc))
    except (ValueError,TypeError,KeyError,OSError,protocol.sqlite3.Error):return protocol.hold("PAIR_REGISTRY_OR_IDENTITY_UNAVAILABLE")


class PinnedConnection(http.client.HTTPSConnection):
    """Explicit out-of-band exact leaf pin, checked before every HTTP send/reconnect."""
    def __init__(self,url,pin,context):
        u=endpoint(url);self.pin=pin
        super().__init__(u.hostname,u.port or 443,context=context,timeout=20)
    def connect(self):
        super().connect()
        actual=hashlib.sha256(self.sock.getpeercert(binary_form=True)).hexdigest()
        if not hmac.compare_digest(actual,self.pin):
            self.close();plan.fail("PAIR_TLS_PIN_MISMATCH")


def pin_context():
    # Isolated enrollment bootstrap ONLY. We check the pre-shared exact leaf
    # fingerprint before sending ANY secret; never use this for ordinary API.
    ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT);ctx.check_hostname=False;ctx.verify_mode=ssl.CERT_NONE
    ctx.minimum_version=ssl.TLSVersion.TLSv1_2
    return ctx


def post(url,pin,context,route,body,headers=None):
    connection=PinnedConnection(url,pin,context)
    try:
        payload=json.dumps(body,ensure_ascii=True,separators=(",",":")).encode()
        require(len(payload)<=MAX_REQUEST,"PAIR_REQUEST_TOO_LARGE")
        connection.connect()  # explicitly pin before constructing/sending any HTTP credentials
        connection.request("POST",route,body=payload,headers={"Content-Type":"application/json",**(headers or {})})
        response=connection.getresponse(); result=protocol.read_json(response.read(MAX_RESPONSE+1),MAX_RESPONSE)
        require(response.status in (200,400,401,404,429),"PAIR_UNEXPECTED_RESPONSE")
        return result
    finally:connection.close()


def verified_context(ca):
    require(isinstance(ca,str) and len(ca.encode("utf-8"))<=32768 and ca.count("-----BEGIN CERTIFICATE-----")==1 and ca.count("-----END CERTIFICATE-----")==1 and "PRIVATE KEY" not in ca,"PAIR_SINGLE_PUBLIC_CA_REQUIRED")
    ctx=ssl.create_default_context(cadata=ca);ctx.minimum_version=ssl.TLSVersion.TLSv1_2
    return ctx


def host_pair(registry,owner,url,cert,ca,ttl):
    """Verify live endpoint, exact leaf and owner grant BEFORE creating local one-time code."""
    pin=cert_pin(cert);bundle=public_ca(ca);grant=registry.authorized.get(owner)
    require(grant is not None,"PAIR_OWNER_NOT_CONFIGURED")
    request={"schemaVersion":1,"repository":protocol.REPO_ID,"repoSha":registry.sha,"action":"list"}
    response=post(url,pin,verified_context(bundle),protocol.ROUTE,request,{"Authorization":"Bearer "+grant[0],"X-Forge-Owner":owner})
    require(response.get("status")=="CLAIMS_COMPLETE" and response.get("claimsComplete") is True and response.get("repository")==protocol.REPO_ID and response.get("repoSha")==registry.sha and response.get("enrollmentEnabled") is True and isinstance(response.get("claims"),list) and len(response["claims"])<=plan.MAX_CLAIMS and all(isinstance(c,dict) for c in response["claims"]),"PAIR_LIVE_SERVICE_NOT_ENROLLMENT_READY")
    require(not any(c.get("owner")==owner for c in response.get("claims",[])),"PAIR_OWNER_HAS_ACTIVE_CLAIM")
    return issue(registry,owner,url,pin,ttl)


def obtain(code_data):
    """Pair pin before secret; authenticated standard CA/SAN + same leaf before persistence."""
    raw={"schemaVersion":1,"repository":protocol.REPO_ID,"repoSha":code_data["repoSha"],"owner":code_data["owner"],"pairId":code_data["pairId"],"secret":code_data["secret"]}
    response=post(code_data["endpoint"],code_data["fingerprint"],pin_context(),ROUTE,raw)
    if response.get("status")=="HOLD":plan.fail("PAIR_REFUSED_OR_EXPIRED")
    require(set(response)=={"status","repository","repoSha","owner","auth","caPem"} and response["status"]=="ENROLLED" and response["repository"]==protocol.REPO_ID and response["repoSha"]==code_data["repoSha"] and response["owner"]==code_data["owner"],"PAIR_INVALID_RECEIPT")
    auth=response["auth"];require(isinstance(auth,dict) and set(auth)=={"owner","token"} and auth["owner"]==code_data["owner"],"PAIR_OWNER_RECEIPT_MISMATCH")
    protocol.token(auth["token"]);ca=response["caPem"];ctx=verified_context(ca)
    req={"schemaVersion":1,"repository":protocol.REPO_ID,"repoSha":code_data["repoSha"],"action":"list"}
    check=post(code_data["endpoint"],code_data["fingerprint"],ctx,protocol.ROUTE,req,{"Authorization":"Bearer "+auth["token"],"X-Forge-Owner":auth["owner"]})
    require(check.get("status")=="CLAIMS_COMPLETE" and check.get("repository")==protocol.REPO_ID and check.get("repoSha")==code_data["repoSha"] and check.get("claimsComplete") is True and isinstance(check.get("claims"),list) and len(check["claims"])<=plan.MAX_CLAIMS,"PAIR_CA_OR_AUTH_VERIFICATION_FAILED")
    return auth,ca


def private_sddl(value,sid):
    # icacls /save emits locale-independent DACL SDDL, not display names.
    # Exact protected two-ACE user+SYSTEM allow-list, inheritable to files/dirs.
    m=re.fullmatch(r"D:P(?:AI|AR)*(\([^()]+\)\([^()]+\))",value)
    if not m:return False
    principals=set()
    for ace in re.findall(r"\(([^()]+)\)",m.group(1)):
        fields=ace.split(";")
        if len(fields)!=6 or fields[0]!="A" or fields[1] not in {"OICI","CIOI"} or fields[2].casefold() not in {"fa","0x1f01ff"} or fields[3] or fields[4]:return False
        principals.add("S-1-5-18" if fields[5]=="SY" else fields[5])
    return principals=={sid,"S-1-5-18"}


def current_user_sid():
    raw = subprocess.check_output(["whoami", "/user", "/fo", "csv", "/nh"],
                                  stderr=subprocess.DEVNULL, timeout=10)
    match = re.search(rb"S-1-(?:\d+-)*\d+", raw)
    return match.group().decode("ascii") if match else None


@contextmanager
def _private_win_attributes(directory):
    """Allocate the complete explicit security descriptor for a single NEW object."""
    import ctypes as ct
    from ctypes import wintypes as wt

    class Attributes(ct.Structure):
        _fields_ = [("length", wt.DWORD), ("descriptor", ct.c_void_p), ("inherit", wt.BOOL)]

    sid = current_user_sid()
    require(sid is not None, "PAIR_LOCAL_OWNER_UNKNOWN")
    flags = "OICI" if directory else ""
    sddl = f"O:{sid}D:P(A;{flags};FA;;;{sid})(A;{flags};FA;;;SY)"
    kernel = ct.WinDLL("kernel32", use_last_error=True)
    convert = ct.WinDLL("advapi32", use_last_error=True).ConvertStringSecurityDescriptorToSecurityDescriptorW
    convert.argtypes = [wt.LPCWSTR, wt.DWORD, ct.POINTER(ct.c_void_p), ct.POINTER(wt.DWORD)]
    convert.restype = wt.BOOL
    kernel.LocalFree.argtypes = [ct.c_void_p]
    kernel.LocalFree.restype = ct.c_void_p
    descriptor = ct.c_void_p()
    if not convert(sddl, 1, ct.byref(descriptor), None):
        raise ct.WinError(ct.get_last_error())
    try:
        yield kernel, Attributes(ct.sizeof(Attributes), descriptor, False)
    finally:
        kernel.LocalFree(descriptor)


def create_private_file(path):
    """Exclusive creation with explicit owner and protected DACL before any write."""
    if os.name != "nt":
        return os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    import ctypes as ct
    from ctypes import wintypes as wt
    import msvcrt

    with _private_win_attributes(directory=False) as (kernel, attrs):
        create = kernel.CreateFileW
        create.argtypes = [wt.LPCWSTR, wt.DWORD, wt.DWORD, ct.POINTER(type(attrs)),
                           wt.DWORD, wt.DWORD, wt.HANDLE]
        create.restype = wt.HANDLE
        kernel.CloseHandle.argtypes = [wt.HANDLE]
        # GENERIC_WRITE, no sharing, CREATE_NEW, FILE_ATTRIBUTE_NORMAL.
        handle = create(str(path), 0x40000000, 0, ct.byref(attrs), 1, 0x80, None)
        if handle == wt.HANDLE(-1).value:
            raise ct.WinError(ct.get_last_error())
        try:
            return msvcrt.open_osfhandle(handle, os.O_WRONLY | os.O_BINARY)
        except BaseException:
            kernel.CloseHandle(handle)
            raise


def create_private_directory(path):
    """Create exactly one NEW directory; never repair or reuse an existing ACL."""
    if os.name != "nt":
        os.mkdir(path, mode=0o700)
        return
    import ctypes as ct
    from ctypes import wintypes as wt

    with _private_win_attributes(directory=True) as (kernel, attrs):
        create = kernel.CreateDirectoryW
        create.argtypes = [wt.LPCWSTR, ct.POINTER(type(attrs))]
        create.restype = wt.BOOL
        if not create(str(path), ct.byref(attrs)):
            raise ct.WinError(ct.get_last_error())


def restricted_directory(output,repo):
    p=Path(output);root=Path(repo).resolve(strict=True)
    require(p.is_absolute() and not p.exists() and not p.is_symlink() and p.parent.is_dir(),"PAIR_NEW_LOCAL_DIRECTORY_REQUIRED")
    require(p.parent.resolve(strict=True)==p.parent and not p.resolve().is_relative_to(root),"PAIR_LINKED_OR_REPO_OUTPUT_DENIED")
    require(not str(p).startswith(("\\\\","//")),"PAIR_LOCAL_OUTPUT_REQUIRED")
    if os.name=="nt":
        import ctypes
        require(ctypes.windll.kernel32.GetDriveTypeW(str(p.anchor))==3,"PAIR_LOCAL_FIXED_DISK_REQUIRED")
    # Exclusive creation happens before the cleanup block: a competing existing
    # directory is never touched, and the protection exists before any content.
    create_private_directory(p)
    created=p.lstat()
    try:
        require(p.resolve(strict=True)==p and not p.is_symlink() and not getattr(p,"is_junction",lambda:False)(),"PAIR_LINKED_OUTPUT_DENIED")
        if os.name=="nt":
            from claims_client import ClientRefusal, windows_sddl
            sid=current_user_sid()
            require(sid is not None,"PAIR_LOCAL_OWNER_UNKNOWN")
            try:
                descriptor=windows_sddl(p)
            except ClientRefusal:
                plan.fail("PAIR_PRIVATE_ACL_UNVERIFIED")
            owner,sep,dacl=descriptor.partition("D:")
            require(sep and owner=="O:"+sid and private_sddl("D:"+dacl,sid),"PAIR_PRIVATE_ACL_UNVERIFIED")
        else:
            st=p.stat();require(st.st_uid==os.getuid() and stat.S_IMODE(st.st_mode)&0o077==0,"PAIR_PRIVATE_ACL_UNVERIFIED")
        return p
    except BaseException:
        # Only clean up a still-identical empty directory we created. On a
        # changed/linked path, or uncertain cleanup, fail closed and retain it.
        try:
            if (stat.S_ISDIR(created.st_mode) and p.resolve(strict=True)==p and not p.is_symlink()
                    and not getattr(p,"is_junction",lambda:False)() and os.path.samestat(created,p.lstat())):
                p.rmdir()
        except OSError:
            pass
        raise


def enroll(code,repo,sha,output):
    protocol.identity(repo,sha);data=decode(code,sha);p=restricted_directory(output,repo);created=[]
    try:
        auth,ca=obtain(data)
        protocol.identity(repo,sha)
        require(p.resolve(strict=True)==p and not p.is_symlink() and not getattr(p,"is_junction",lambda:False)(),"PAIR_LINKED_OUTPUT_DENIED")
        for name,value in (("auth.json",json.dumps(auth,ensure_ascii=True)),("ca.pem",ca),
                           ("client-pin.json",json.dumps({"endpoint":data["endpoint"],"repoSha":sha,"owner":data["owner"],"leafSha256":data["fingerprint"],"authFile":"auth.json","caFile":"ca.pem"},ensure_ascii=True))):
            dest=p/name
            fd=create_private_file(dest)
            with os.fdopen(fd,"w",encoding="utf-8",newline="\n") as f:
                created.append(dest);f.write(value)
        return {"status":"ENROLLED","repoSha":sha,"owner":data["owner"],"directory":str(p),"endpoint":data["endpoint"]}
    except BaseException:
        for f in created:f.unlink()
        p.rmdir();raise
