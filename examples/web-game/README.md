# Engine-neutral web game example

Rocket Run is a small playable HTML/CSS/JavaScript-module game. It needs no Godot,
WebAssembly, build tools, external requests, or Ayrport SDK to play. Its optional service panel demonstrates the platform API.

From the repository root:

```sh
python3 examples/web-game/package.py
```

Upload `examples/web-game/dist/rocket-run.zip` through a game's **Browser build**
section in the Ayrport studio. The [README](../../README.md#run-it-on-your-computer) says how to run
Ayrport for this. When the first release is ready, select **Open private preview**.
For later builds, use **Preview this release** before activating. Catch the rocket ten times, then restart. Both the JavaScript module and CSS
are loaded from the game's own origin.

The manifest uses schema v2, `runtime: "web"`, and the root `index.html` entrypoint.
`engine` is optional descriptive metadata; it does not select permissions or validation rules.
The manifest itself is optional: a ZIP with `index.html` at its root, or inside one folder that
holds everything, is the same game ([contracts](../../docs/contracts.md#browser-game-package-and-processing)).

The packaging script includes the shared `sdk/javascript/ayrport.v2.js`. The service panel
lets you save/load progress, submit/read best scores, create/join rooms, send durable turns,
and connect live. Rocket catches broadcast live events when connected. **Invite a friend** opens
Ayrport's dialog with a link that brings another player of the same game into the room.
Publish to an audience that includes both players and use separate browser profiles so each can
sign in independently.
Preview rooms and scores are separate from published play. The first score in a preview makes the scoreboard `rockets`; make it
under **Scores** in Creator studio if you publish without trying that.

For standalone gameplay, extract the ZIP and serve the extracted files with a local HTTP
server. The rocket game works; the optional services report that Ayrport is unavailable.
See [Game services SDK](../../docs/game-services.md) for the contract and limitations.

## Try the same game in Explore

Run `python3 examples/web-game/package.py --gamelets` to build
`examples/web-game/dist/rocket-run-gamelets.zip`. The optional package declares
`quick-catch` in its release manifest. Preview the challenge in Studio after uploading.
The same rocket and click handler now ask for three catches in 20 seconds.
The default package keeps the regular ten-catch game and service panel. This is a free example. For paid versions, supply a separate challenge with no protected code or assets.

[game.mjs](game.mjs) reads `Ayrport.game.gamelet` before connecting services.
[gamelet.mjs](gamelet.mjs) checks the host window, exact origin, protocol and launch
nonce before starting the timer. Pausing stops the timer. Restarting resets the round.
The silent demo sends a single outcome per attempt. A game with sound should also
handle the host's mute setting. See the [gamelet protocol](../../docs/gamelets.md).
