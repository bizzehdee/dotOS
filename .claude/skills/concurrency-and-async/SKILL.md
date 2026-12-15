---
name: concurrency-and-async
description: .NET asynchrony and concurrency - default to async for anything that waits, never block on async code, thread CancellationToken through, bound parallelism, and keep shared state safe. USE FOR writing or reviewing async and await code in .NET, adding a method that performs I/O, threading a CancellationToken, parallelising work, diagnosing a deadlock or a thread-safety bug, or choosing between Task and ValueTask. DO NOT USE FOR general throughput tuning - see performance-discipline.
---

<!-- GENERATED FILE. Do not edit.
     Source: standards/*.md in the agent-framework repository.
     Standards version: ff46f3c4 | stacks: dotnet -->

Read `.agents/skills/concurrency-and-async/SKILL.md` in full before starting this work, then
follow it. That file is the standard; this one only points at it.
