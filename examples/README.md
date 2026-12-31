# Examples

[Rocket Run](rocket-run) is a small game with everything that a title can use: saves, a leaderboard, an achievement, rooms with
friends and a preview for Explore. It is a folder of web files with an `ayr.json`, without a build step.

The format's command plays, checks and packs it (the [format's documentation](https://ayrport.org/docs/) says how to get it):

```bash
ayrport dev examples/rocket-run      # plays it and starts anew after each change
ayrport check examples/rocket-run
ayrport pack examples/rocket-run
```

`npm run downloads` in `spa/ayrport` packs it too, into `public/sdk/rocket-run.ayr`, which creators download from Creator
Studio. Run it after each change here: CI compares the two. It also renews `ayrport.js`, the format's SDK.

`labels.json` has [labels](../docs/labels.md) for an installation that wants the ones we use.
