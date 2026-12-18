# Where to inspect the Windows client

[Architecture](architecture.md) · [Mermaid](flow.mmd) · [Validation](validation.md)

These are the boundaries to check when diagnosing a missed interruption, a misplaced marker or a task that stopped unexpectedly.

| Question | Code and checks |
| --- | --- |
| Who owns the microphone and the API key? | [DesktopVoice](../src/Groundfly.Windows/DesktopVoice.cs) checks authorization. [Native signaling](../src/Groundfly.Core/QwenRtcSignaling.cs) authenticates the offer. The [WebView2 peer](../src/Groundfly.Windows/Media/peer.js) handles media and events without the key. |
| Which display did the point refer to? | [DisplayMap](../src/Groundfly.Windows/DisplayMap.cs) maps active and thumbnail tiles back to physical pixels. [Composition tests](../tests/Groundfly.Windows.Tests/DisplayCompositionTests.cs) cover negative monitor origins, DPI and padding. |
| Why did the preview disappear? | [Speech onset](../src/Groundfly.Core/SpeechOnset.cs), [intent ownership](../src/Groundfly.Core/LiveIntent.cs) and [draft validation](../src/Groundfly.Core/DraftPreview.cs) can retire a pending request before input. |
| Did the edit happen? | [Dispatch](../src/Groundfly.Windows/DesktopDispatch.cs) checks focus and user intervention. [Progress](../src/Groundfly.Core/DesktopProgress.cs) distinguishes an issued edit from a verified change. An unknown outcome requires inspection. |
| Did model access work? | [Connection check](../src/Groundfly.Core/QwenConnectionCheck.cs) requires an actual voice turn and a matching final answer. [Dialog tests](../tests/Groundfly.Windows.Tests/ProviderSettingsTests.cs) cover changes, cancellation and retry. |
| What triggered the next decision? | [Collaboration](../src/Groundfly.Core/Collaboration.cs) distinguishes visible changes from explicit handback. The [screen reader](../src/Groundfly.Windows/TaskScreenReader.cs) can add fresh evidence to an existing [RTC tool result](../src/Groundfly.Core/QwenTrackPlanner.cs). The [Windows trial](../tests/Groundfly.Windows.Tests/RtcAcceptanceSilent.cs) requires one utterance, a new number and one verified write. |
