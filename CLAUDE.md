@AGENTS.md

# Delegating to subagents

This section applies until the exit gate: the seven engine tasks that the owner set on 2026-12-03 (Sandbox verification, Vulkan and Metal rendering, cleanup, issue sweep, .NET 11 and scripting exposure, CLI and MCP coverage, new-project setup) are finished and verified. Remove this section once they are.

- Run every subagent and workflow agent on Claude Sonnet 5.5 at high effort (`model: sonnet`, `effort: high`).
- Give each agent clear and precise instructions, as Anthropic's documentation asks: [prompting best practices](https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/claude-prompting-best-practices), [prompting Claude Sonnet 5.5](https://platform.claude.com/docs/en/build-with-claude/prompt-engineering/prompting-claude-sonnet-5-5) and [subagents](https://code.claude.com/docs/en/sub-agents).
  - State the goal and why it matters, the files or area, the limits, what "done" means, and the exact form of the answer.
  - Write the steps as a numbered list when their order matters, and put context, task, rules and output format in separate XML tags.
  - Ask for code to be read before it is described, and for a real build or test run before a change is reported as done.
  - Say what is out of scope: no features, files or refactors that were not asked for.
