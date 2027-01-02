[Keebzy](../README.md) · [Setup](setup.md) · **How it works** · [Reference](reference.md)

# One set of controls for your agents

![Agents in apps, editors and terminals connect through Keebzy to Chrome and Windows.](media/connections.png)

The computer controls live on your PC. Each agent connects to the same local runtime. You can change AI providers without changing browsers, signing in to a separate browser or setting up a new desktop.

## Connect from your app or terminal

An app that supports local MCP starts Keebzy directly. On Windows the [terminal client](setup.md#terminal-access) keeps that same connection open for agents that can run local commands. Each conversation gets its own observations. Give independent agents separate sessions.

In both cases, Keebzy exposes only the tools for the chosen setup. The app still decides what its agent can do. Keebzy keeps local settings, Stop state and activity records on your PC. The AI app decides where it sends [tool results](reference.md#access-and-local-data).

## Switch between Chrome and Windows

The Chrome extension works in the profile you pair. It reads the controls on permitted pages. On macOS and Linux the [Unix companion](unix.md#desktop-scope) uses Accessibility or AT-SPI and an on-screen Stop button. On Windows the desktop helper uses UI Automation to find controls by name and role in accessible windows. Elevated windows and protected apps stay out of reach.

With both routes enabled, an agent can work across Chrome and desktop windows seamlessly in the same session without switching modes or losing observations. Background Windows UI Automation runs in parallel across separate windows while foreground mouse and keyboard input stay serialized.

## Share a browser

One agent can keep working in its own tab while you review another agent’s request. Keebzy reserves new tabs for the agent that opened them and blocks conflicting actions before they reach Chrome. You can see who is working by the label and color on each tab group.

[Session rules](reference.md#running-several-agents) cover shared clients, disconnected agents and tab ownership.

## Get the result with the action

A form fill can set up to 30 fields, press one button and return the updated page or window. For controls that appear in sequence, [verified actions](reference.md#verified-actions) can wait and check progress locally. An uncertain outcome calls for inspection. Keebzy won’t send the click again on its own.

Fewer calls can save time between the agent and the computer. The [measured results](trials.md) also show where extra checks took longer.

## Decide when to intervene

[Choose a mode](reference.md#choose-how-agents-work) for observation, review or authorized execution. Stop blocks new actions through Keebzy across connected apps. It survives restarts. Your chats can keep running and an action already sent may finish. Check the result before you resume.

[Implementation decisions](adr/0001-architecture.md) · [Verification](verification.md) · [Add an adapter](porting.md)
