"""
Patch BfVietnam.exe (v1.21, already large-address-aware) so it can use the memory above 2 GB without crashing.

WHY. The effect code statically linked into the exe (D3DX) tells a parameter NAME from a HANDLE by the top bit of the
value: a handle is the bitwise NOT of a pointer to a handle object, a name is a pointer to a string (0x00AB7F31 and
six more sites: `and eax, 0x7FFFFFFF / cmp / je string / not`). Both assume everything it touches lies below 2 GB.
Once loading pushes the game's own heap past 2 GB, a name or a handle object lands up there, is read as the other
kind, and the client dies (0x00AB7F6D, 0x00AABC6B, 0x00AAC2E2 - al_vietnas, 2026-11-30). The full crash dump showed
the game had 1.86 GB still free above 2 GB: it was not out of memory.

WHAT FILLS THE LOW 2 GB (same dump): 917 MB of large blocks on the PROCESS heap - Direct3D's copies of the textures
(1024 px DXT1 lightmaps are exactly the 684 KB blocks) - against 57 MB on the exe's own CRT heap, which holds the
effect data and the strings.

THE PATCH. A new section, .mem4gb, runs first at start-up:
  * hooks ntdll!NtAllocateVirtualMemory and NtAllocateVirtualMemoryEx: a request to RESERVE 256 KB or more for this
    process, at no fixed address, gets MEM_TOP_DOWN - it is placed from 4 GB downwards. (Not only reserve+commit in
    one call: the heap reserves a large block, guard pages and all, and commits it in a second call - the first
    version matched only the single call and moved nothing, 2026-11-30.)
  * EXCEPT while the exe's own HeapAlloc / HeapReAlloc / VirtualAlloc are running (their import-table entries are
    pointed at wrappers that raise a per-thread counter in a TLS slot) - so the exe's heap, the effect data and the
    strings stay low, where D3DX needs them, and Direct3D's texture copies go high.
  * The exe's own heap (its segments and large blocks alike) is reserved while the exe is allocating, so it stays
    low: the effect data and the strings with it.
Then it jumps to the existing entry stub (which loads BFVRadio.dll and BFVWeather.dll) and on to the game.
If anything it needs is missing it does nothing and the game starts as before.

usage: python patch_mem4gb.py <BfVietnam.exe> [--write]      (a backup <exe>.before_mem4gb is made first)
       python patch_mem4gb.py <BfVietnam.exe> --undo           (puts the backup back)
"""
import os, shutil, struct, sys
import pefile
from keystone import Ks, KS_ARCH_X86, KS_MODE_32
import capstone

exe = sys.argv[1]
backup = exe + '.before_mem4gb'
if '--undo' in sys.argv:
    if not os.path.exists(backup): sys.exit('no backup to restore: ' + backup)
    shutil.copy2(backup, exe); print('restored', exe, 'from', backup); sys.exit(0)

pe = pefile.PE(exe)
if any(s.Name.rstrip(b'\0') == b'.mem4gb' for s in pe.sections): sys.exit('already patched (.mem4gb present)')
if not pe.FILE_HEADER.Characteristics & 0x20: sys.exit('the exe is not large-address-aware - this patch is for one that is')
oh = pe.OPTIONAL_HEADER
IB = oh.ImageBase
iat = {}
for e in pe.DIRECTORY_ENTRY_IMPORT:
    for i in e.imports:
        if i.name: iat[i.name.decode()] = i.address
need = ['TlsAlloc', 'GetModuleHandleA', 'GetProcAddress', 'VirtualProtect', 'HeapAlloc', 'HeapReAlloc', 'VirtualAlloc']
missing = [n for n in need if n not in iat]
if missing: sys.exit('missing imports: ' + ', '.join(missing))
old_entry = IB + oh.AddressOfEntryPoint

# ---- the new section ----
last = pe.sections[-1]
sect_va = (last.VirtualAddress + last.Misc_VirtualSize + oh.SectionAlignment - 1) // oh.SectionAlignment * oh.SectionAlignment
B = IB + sect_va
TLS, PNT, PNTEX, ORIG_HA, ORIG_HRA, ORIG_VA, OLDP, OLDP2 = (B + o for o in (0, 4, 8, 0xC, 0x10, 0x14, 0x18, 0x1C))
S_NTDLL, S_NT, S_NTEX = B + 0x40, B + 0x50, B + 0x70
TR1, TR2 = B + 0x100, B + 0x110
CODE = B + 0x200
IAT_LO = min(iat[n] for n in ('HeapAlloc', 'HeapReAlloc', 'VirtualAlloc')) & ~0xFFF
IAT_SPAN = (max(iat[n] for n in ('HeapAlloc', 'HeapReAlloc', 'VirtualAlloc')) + 4 - IAT_LO + 0xFFF) & ~0xFFF

asm = f'''
init:
    pushal
    pushfd
    call dword ptr [{iat['TlsAlloc']:#x}]
    mov dword ptr [{TLS:#x}], eax
    cmp eax, 64
    jae done
    push {S_NTDLL:#x}
    call dword ptr [{iat['GetModuleHandleA']:#x}]
    test eax, eax
    jz done
    mov ebx, eax
    push {S_NT:#x}
    push ebx
    call dword ptr [{iat['GetProcAddress']:#x}]
    mov dword ptr [{PNT:#x}], eax
    push {S_NTEX:#x}
    push ebx
    call dword ptr [{iat['GetProcAddress']:#x}]
    mov dword ptr [{PNTEX:#x}], eax
    cmp dword ptr [{PNT:#x}], 0
    jz done
    ; the exe's own allocators: through wrappers that mark the thread as "the exe is allocating"
    push {OLDP:#x}
    push 0x40
    push {IAT_SPAN:#x}
    push {IAT_LO:#x}
    call dword ptr [{iat['VirtualProtect']:#x}]
    test eax, eax
    jz done
    mov eax, dword ptr [{iat['HeapAlloc']:#x}]
    mov dword ptr [{ORIG_HA:#x}], eax
    mov dword ptr [{iat['HeapAlloc']:#x}], wrap_ha
    mov eax, dword ptr [{iat['HeapReAlloc']:#x}]
    mov dword ptr [{ORIG_HRA:#x}], eax
    mov dword ptr [{iat['HeapReAlloc']:#x}], wrap_hra
    mov eax, dword ptr [{iat['VirtualAlloc']:#x}]
    mov dword ptr [{ORIG_VA:#x}], eax
    mov dword ptr [{iat['VirtualAlloc']:#x}], wrap_va
    push {OLDP2:#x}
    push dword ptr [{OLDP:#x}]
    push {IAT_SPAN:#x}
    push {IAT_LO:#x}
    call dword ptr [{iat['VirtualProtect']:#x}]
    ; the hooks
    mov esi, dword ptr [{PNT:#x}]
    mov edi, {TR1:#x}
    mov edx, hook_nt
    call install
    mov esi, dword ptr [{PNTEX:#x}]
    mov edi, {TR2:#x}
    mov edx, hook_ntex
    call install
done:
    popfd
    popal
    jmp {old_entry:#x}

; esi = the ntdll stub (mov eax, imm32 / mov edx, ... / call edx / ret n), edi = its trampoline, edx = the hook
install:
    test esi, esi
    jz inst_ret
    cmp byte ptr [esi], 0xB8
    jne inst_ret
    mov eax, dword ptr [esi]
    mov dword ptr [edi], eax
    mov al, byte ptr [esi + 4]
    mov byte ptr [edi + 4], al
    mov byte ptr [edi + 5], 0xE9
    lea eax, [esi + 5]
    lea ecx, [edi + 10]
    sub eax, ecx
    mov dword ptr [edi + 6], eax
    push edx
    push {OLDP:#x}
    push 0x40
    push 5
    push esi
    call dword ptr [{iat['VirtualProtect']:#x}]
    pop edx
    test eax, eax
    jz inst_ret
    mov eax, edx
    lea ecx, [esi + 5]
    sub eax, ecx
    mov dword ptr [esi + 1], eax
    mov byte ptr [esi], 0xE9
    push {OLDP2:#x}
    push dword ptr [{OLDP:#x}]
    push 5
    push esi
    call dword ptr [{iat['VirtualProtect']:#x}]
inst_ret:
    ret

; NtAllocateVirtualMemory(Process, *Base, ZeroBits, *Size, Type, Protect)
hook_nt:
    mov eax, dword ptr [{TLS:#x}]
    mov eax, dword ptr fs:[eax*4 + 0xe10]
    test eax, eax
    jnz nt_go
    cmp dword ptr [esp + 4], -1
    jne nt_go
    mov eax, dword ptr [esp + 8]
    test eax, eax
    jz nt_go
    cmp dword ptr [eax], 0
    jne nt_go
    test dword ptr [esp + 0x14], 0x2000
    jz nt_go
    mov eax, dword ptr [esp + 0x10]
    test eax, eax
    jz nt_go
    cmp dword ptr [eax], 0x40000
    jb nt_go
    or dword ptr [esp + 0x14], 0x100000
nt_go:
    jmp {TR1:#x}

; NtAllocateVirtualMemoryEx(Process, *Base, *Size, Type, Protect, Params, Count)
hook_ntex:
    mov eax, dword ptr [{TLS:#x}]
    mov eax, dword ptr fs:[eax*4 + 0xe10]
    test eax, eax
    jnz ex_go
    cmp dword ptr [esp + 4], -1
    jne ex_go
    mov eax, dword ptr [esp + 8]
    test eax, eax
    jz ex_go
    cmp dword ptr [eax], 0
    jne ex_go
    test dword ptr [esp + 0x10], 0x2000
    jz ex_go
    mov eax, dword ptr [esp + 0xc]
    test eax, eax
    jz ex_go
    cmp dword ptr [eax], 0x40000
    jb ex_go
    or dword ptr [esp + 0x10], 0x100000
ex_go:
    jmp {TR2:#x}

; the exe's HeapAlloc(heap, flags, size)
wrap_ha:
    mov eax, dword ptr [{TLS:#x}]
    inc dword ptr fs:[eax*4 + 0xe10]
    push dword ptr [esp + 0xc]
    push dword ptr [esp + 0xc]
    push dword ptr [esp + 0xc]
    call dword ptr [{ORIG_HA:#x}]
    mov ecx, dword ptr [{TLS:#x}]
    dec dword ptr fs:[ecx*4 + 0xe10]
    ret 0xc

; the exe's HeapReAlloc(heap, flags, mem, size)
wrap_hra:
    mov eax, dword ptr [{TLS:#x}]
    inc dword ptr fs:[eax*4 + 0xe10]
    push dword ptr [esp + 0x10]
    push dword ptr [esp + 0x10]
    push dword ptr [esp + 0x10]
    push dword ptr [esp + 0x10]
    call dword ptr [{ORIG_HRA:#x}]
    mov ecx, dword ptr [{TLS:#x}]
    dec dword ptr fs:[ecx*4 + 0xe10]
    ret 0x10

; the exe's VirtualAlloc(address, size, type, protect)
wrap_va:
    mov eax, dword ptr [{TLS:#x}]
    inc dword ptr fs:[eax*4 + 0xe10]
    push dword ptr [esp + 0x10]
    push dword ptr [esp + 0x10]
    push dword ptr [esp + 0x10]
    push dword ptr [esp + 0x10]
    call dword ptr [{ORIG_VA:#x}]
    mov ecx, dword ptr [{TLS:#x}]
    dec dword ptr fs:[ecx*4 + 0xe10]
    ret 0x10
'''
ks = Ks(KS_ARCH_X86, KS_MODE_32)
asm = chr(10).join(l for l in asm.splitlines() if not l.strip().startswith(';'))   # keystone reads ';' as a separator
for ln in asm.splitlines():
    try: ks.asm(ln.strip() if ln.strip() and not ln.strip().endswith(':') else 'nop', CODE)
    except Exception as e:
        if not any(t in ln for t in ('wrap_', 'hook_', 'install', 'done', 'inst_ret', 'nt_go', 'ex_go')): print('BAD LINE:', ln, e)
code, _ = ks.asm(asm, CODE)
code = bytes(code)
body = bytearray(0x200) + code
body[0x40:0x40 + 10] = b'ntdll.dll\0'
body[0x50:0x50 + 24] = b'NtAllocateVirtualMemory\0'
body[0x70:0x70 + 26] = b'NtAllocateVirtualMemoryEx\0'
vsize = len(body)
raw = (vsize + oh.FileAlignment - 1) // oh.FileAlignment * oh.FileAlignment
body += bytes(raw - len(body))

# show it
md = capstone.Cs(capstone.CS_ARCH_X86, capstone.CS_MODE_32)
n = sum(1 for _ in md.disasm(code, CODE))
print(f'.mem4gb at {B:#x}: {len(code)} bytes of code ({n} instructions), entry {old_entry:#x} -> {CODE:#x}')
print(f'IAT range made writable: {IAT_LO:#x} + {IAT_SPAN:#x}')

if '--write' not in sys.argv:
    for i in list(md.disasm(code, CODE))[:12]: print('   ', hex(i.address), i.mnemonic, i.op_str)
    print('dry run - add --write'); sys.exit(0)

# ---- write: new section header + data, entry point, image size ----
hdr_off = last.get_file_offset() + 40
if hdr_off + 40 > oh.SizeOfHeaders: sys.exit('no room for another section header')
data = bytearray(open(exe, 'rb').read())
file_end = len(data)
raw_ptr = (file_end + oh.FileAlignment - 1) // oh.FileAlignment * oh.FileAlignment
data += bytes(raw_ptr - file_end)
sec = struct.pack('<8sIIIIIIHHI', b'.mem4gb', vsize, sect_va, raw, raw_ptr, 0, 0, 0, 0, 0xE0000020)
data[hdr_off:hdr_off + 40] = sec
data += body
nsec_off = pe.FILE_HEADER.get_file_offset() + 2
struct.pack_into('<H', data, nsec_off, pe.FILE_HEADER.NumberOfSections + 1)
opt = oh.get_file_offset()
struct.pack_into('<I', data, opt + 16, CODE - IB)                          # AddressOfEntryPoint
struct.pack_into('<I', data, opt + 56, (sect_va + vsize + oh.SectionAlignment - 1) // oh.SectionAlignment * oh.SectionAlignment)   # SizeOfImage
pe.close()                                                                  # pefile keeps the file mapped
if not os.path.exists(backup): shutil.copy2(exe, backup)
open(exe, 'wb').write(data)
check = pefile.PE(exe)
print('written; backup', backup)
print('sections now:', [s.Name.rstrip(b'\0').decode() for s in check.sections], 'entry', hex(check.OPTIONAL_HEADER.AddressOfEntryPoint + IB), 'SizeOfImage', hex(check.OPTIONAL_HEADER.SizeOfImage))
