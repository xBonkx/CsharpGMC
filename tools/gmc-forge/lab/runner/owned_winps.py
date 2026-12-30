"""Fixed internal WinPS process containment. No public launch CLI."""
from __future__ import annotations

import ctypes
from ctypes import wintypes
import os
import subprocess
import threading
import time

MAX_STDOUT=65536
CREATE_NO_WINDOW=0x08000000
KILL_ON_JOB_CLOSE=0x00002000
JOB_OBJECT_EXTENDED_LIMIT_INFORMATION=9
PROCESS_SET_QUOTA=0x0100
PROCESS_TERMINATE=0x0001


class OwnedProcessError(ValueError):
    """Fixed labels; never raw shell/native errors."""


class BasicLimits(ctypes.Structure):
    _fields_=[("PerProcessUserTimeLimit",ctypes.c_longlong),("PerJobUserTimeLimit",ctypes.c_longlong),
              ("LimitFlags",wintypes.DWORD),("MinimumWorkingSetSize",ctypes.c_size_t),
              ("MaximumWorkingSetSize",ctypes.c_size_t),("ActiveProcessLimit",wintypes.DWORD),
              ("Affinity",ctypes.c_size_t),("PriorityClass",wintypes.DWORD),("SchedulingClass",wintypes.DWORD)]


class IoCounters(ctypes.Structure):
    _fields_=[(name,ctypes.c_ulonglong) for name in
             ("ReadOperationCount","WriteOperationCount","OtherOperationCount",
              "ReadTransferCount","WriteTransferCount","OtherTransferCount")]


class ExtendedLimits(ctypes.Structure):
    _fields_=[("BasicLimitInformation",BasicLimits),("IoInfo",IoCounters),
              ("ProcessMemoryLimit",ctypes.c_size_t),("JobMemoryLimit",ctypes.c_size_t),
              ("PeakProcessMemoryUsed",ctypes.c_size_t),("PeakJobMemoryUsed",ctypes.c_size_t)]


class Job:
    """Owned job handle only; does not use a process name or taskkill on arbitrary PIDs."""
    def __init__(self):
        if os.name!="nt":
            raise OwnedProcessError("WINDOWS_JOB_REQUIRED")
        self.k=ctypes.WinDLL("kernel32",use_last_error=True)
        self.k.CreateJobObjectW.argtypes=[ctypes.c_void_p,wintypes.LPCWSTR]
        self.k.CreateJobObjectW.restype=wintypes.HANDLE
        self.k.SetInformationJobObject.argtypes=[wintypes.HANDLE,ctypes.c_int,ctypes.c_void_p,wintypes.DWORD]
        self.k.SetInformationJobObject.restype=wintypes.BOOL
        self.k.OpenProcess.argtypes=[wintypes.DWORD,wintypes.BOOL,wintypes.DWORD]
        self.k.OpenProcess.restype=wintypes.HANDLE
        self.k.AssignProcessToJobObject.argtypes=[wintypes.HANDLE,wintypes.HANDLE]
        self.k.AssignProcessToJobObject.restype=wintypes.BOOL
        self.k.TerminateJobObject.argtypes=[wintypes.HANDLE,wintypes.UINT]
        self.k.TerminateJobObject.restype=wintypes.BOOL
        self.k.CloseHandle.argtypes=[wintypes.HANDLE]
        self.k.CloseHandle.restype=wintypes.BOOL
        self.handle=self.k.CreateJobObjectW(None,None)
        if not self.handle:
            raise OwnedProcessError("OWNED_JOB_CREATE_FAILED")
        limit=ExtendedLimits()
        limit.BasicLimitInformation.LimitFlags=KILL_ON_JOB_CLOSE
        if not self.k.SetInformationJobObject(self.handle,JOB_OBJECT_EXTENDED_LIMIT_INFORMATION,
                                              ctypes.byref(limit),ctypes.sizeof(limit)):
            self.close()
            raise OwnedProcessError("OWNED_JOB_LIMIT_FAILED")

    def assign(self,process):
        # The reviewed wrapper/driver cannot create any child before the adapter
        # publishes its unique gate. An assignment failure therefore has no app/SQL child.
        handle=self.k.OpenProcess(PROCESS_SET_QUOTA|PROCESS_TERMINATE,False,process.pid)
        if not handle:
            raise OwnedProcessError("OWNED_PROCESS_OPEN_FAILED")
        try:
            if process.poll() is not None or not self.k.AssignProcessToJobObject(self.handle,handle):
                raise OwnedProcessError("OWNED_JOB_ASSIGN_FAILED")
        finally:
            self.k.CloseHandle(handle)

    def close(self):
        if self.handle:
            self.k.CloseHandle(self.handle)
            self.handle=None

    def stop(self):
        if self.handle:
            self.k.TerminateJobObject(self.handle,1)
            self.close()


class OwnedChild:
    """Internal fixed argv only. A reviewed gate must be published after job assignment."""
    def __init__(self,argv):
        self.job=Job()
        env={k:v for k,v in os.environ.items() if not k.upper().startswith("GMC_")}
        self.process=None
        self.reader=None
        self.output=[]
        try:
            self.process=subprocess.Popen(argv,shell=False,stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,
                                          stderr=subprocess.DEVNULL,env=env,creationflags=CREATE_NO_WINDOW)
            self.job.assign(self.process)
        except (OSError,ValueError):
            try:
                if self.process is not None and self.process.poll() is None:
                    self.process.terminate()  # Own process; no gate has ever been published.
            finally:
                self.job.stop()
            raise OwnedProcessError("REVIEWED_PROCESS_CONTAINMENT_FAILED") from None
        def read():
            try:
                self.output.append(self.process.stdout.read(MAX_STDOUT+1))
            except OSError:
                self.output.append(None)
        self.reader=threading.Thread(target=read,daemon=True)
        self.reader.start()

    def wait(self,seconds):
        start=time.monotonic()
        try:
            rc=self.process.wait(timeout=seconds)
            self.reader.join(timeout=max(.1,seconds-(time.monotonic()-start)))
            if (self.reader.is_alive() or not self.output or self.output[0] is None or
                len(self.output[0])>MAX_STDOUT):
                raise OwnedProcessError("REVIEWED_PROCESS_OUTPUT_LIMIT_OR_TIMEOUT")
            stdout=self.output[0].decode("utf-8-sig","strict")
            return rc,stdout
        except (subprocess.TimeoutExpired,UnicodeError):
            raise OwnedProcessError("REVIEWED_PROCESS_TIMEOUT_OR_OUTPUT_UNKNOWN") from None
        finally:
            # Close this owned job; no surviving descendant of this wrapper is released.
            if self.process.poll() is None:
                self.job.stop()
            else:
                self.job.close()
            if not self.reader.is_alive():
                self.process.stdout.close()

    def stop(self):
        self.job.stop()
        try:
            self.process.wait(timeout=2)
        except subprocess.TimeoutExpired:
            pass
