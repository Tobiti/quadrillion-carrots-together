; The step around every hook, for methods with any arguments: what can hold an argument (four registers, their xmm twins
; and the stack) is handed on as it came, and so is what can hold a result (rax and xmm0). The why is in proxy.c.
; Assembled code rather than code written at run time, so Windows knows how to unwind through it.

; HOOKS, how many there can be, comes from build.cmd.
STACK_ARGS equ 32       ; the game's longest methods have 29 parameters

extern run_hook:proc
extern run_original:proc
public hook_stubs
public original_stubs

; Call in proxy.c, which checks these numbers
CALL_REGS  equ 0
CALL_XMM   equ 32
CALL_STACK equ 96
CALL_SIZE  equ 112
FRAME_SIZE equ 32 + CALL_SIZE + 8

.code

; eax: which hook. Puts the arguments in a Call, has the C function work with it and returns the result it leaves there.
STEP macro name, function
name proc frame
    sub rsp, FRAME_SIZE
    .allocstack FRAME_SIZE
    .endprolog
    mov [rsp + 32 + CALL_REGS], rcx
    mov [rsp + 32 + CALL_REGS + 8], rdx
    mov [rsp + 32 + CALL_REGS + 16], r8
    mov [rsp + 32 + CALL_REGS + 24], r9
    movups [rsp + 32 + CALL_XMM], xmm0
    movups [rsp + 32 + CALL_XMM + 16], xmm1
    movups [rsp + 32 + CALL_XMM + 32], xmm2
    movups [rsp + 32 + CALL_XMM + 48], xmm3
    lea rcx, [rsp + FRAME_SIZE + 8 + 32]        ; past the return address and the registers' home
    mov [rsp + 32 + CALL_STACK], rcx
    lea rcx, [rsp + 32]
    mov edx, eax
    call function
    mov rax, [rsp + 32 + CALL_REGS]
    movups xmm0, [rsp + 32 + CALL_XMM]
    add rsp, FRAME_SIZE
    ret
name endp
endm

STEP hook_step, run_hook
STEP original_step, run_original

; void call_with(Call *call, void *function)
call_with proc frame
    push rbx
    .pushreg rbx
    sub rsp, 32 + STACK_ARGS * 8
    .allocstack 32 + STACK_ARGS * 8
    .endprolog
    mov rbx, rcx
    mov rax, rdx
    ; How many arguments there are isn't known: too many are copied, but nothing from beyond the end of the stack.
    mov r10, [rbx + CALL_STACK]
    mov r11, gs:[8]
    sub r11, r10
    cmp r11, STACK_ARGS * 8
    jb short_stack
offs = 0
rept STACK_ARGS / 2
    movups xmm4, [r10 + offs]
    movups [rsp + 32 + offs], xmm4
offs = offs + 16
endm
ready:
    mov rcx, [rbx + CALL_REGS]
    mov rdx, [rbx + CALL_REGS + 8]
    mov r8, [rbx + CALL_REGS + 16]
    mov r9, [rbx + CALL_REGS + 24]
    movups xmm0, [rbx + CALL_XMM]
    movups xmm1, [rbx + CALL_XMM + 16]
    movups xmm2, [rbx + CALL_XMM + 32]
    movups xmm3, [rbx + CALL_XMM + 48]
    call rax
    mov [rbx + CALL_REGS], rax
    movups [rbx + CALL_XMM], xmm0
    add rsp, 32 + STACK_ARGS * 8
    pop rbx
    ret
short_stack:
    sub r11, 8
    jb ready
    mov rcx, [r10 + r11]
    mov [rsp + 32 + r11], rcx
    jmp short_stack
call_with endp

; 16 bytes for each hook. They touch no stack and call nothing, so they need no unwind information.
STUBS macro name, step
align 16
name label byte
which = 0
rept HOOKS
    align 16
    mov eax, which
    jmp step
which = which + 1
endm
endm

STUBS hook_stubs, hook_step
STUBS original_stubs, original_step

end
