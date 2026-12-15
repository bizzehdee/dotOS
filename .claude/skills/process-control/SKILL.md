---
name: process-control
description: Waiting on and killing processes from a shell without matching your own command - capture the PID at launch, wait and kill by PID, use a pidfile across commands, and never match a process by a command-line pattern that the matching command itself contains. USE FOR starting a background or long-running process, waiting for a process or job to finish, polling for completion, killing or stopping a process, or writing any command that uses pgrep, pkill, ps piped to grep, kill, or wait. DO NOT USE FOR diagnosing why a process hangs or crashes - see elimination-debugging. DO NOT USE FOR designing concurrency inside application code - see performance-discipline.
---

<!-- GENERATED FILE. Do not edit.
     Source: standards/*.md in the agent-framework repository.
     Standards version: ff46f3c4 | stacks: dotnet -->

Read `.agents/skills/process-control/SKILL.md` in full before starting this work, then
follow it. That file is the standard; this one only points at it.
