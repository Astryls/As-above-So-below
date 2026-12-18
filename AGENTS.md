# Agent instructions for this repo

## Trunk-based development

`main` is the only integration branch. Keep it functional and ready to release.

- Fetch `origin` before starting work. Use a dedicated worktree and a short-lived branch based on the latest `origin/main` for each task. Never create or use `dev` as an integration branch.
- Open focused pull requests against `main`. Split large features into independently testable, mergeable changes. Keep unfinished functionality disabled where practical.
- Before merging, bring the branch up to date with `origin/main`, run the relevant tests and verify that CI passes.
- Merge only with explicit owner approval. Push directly to `main` only when the owner explicitly requests it.
- After merging, remove the task's branch and worktree once you've verified that all intended work landed and no uncommitted work remains. Leave other agents' worktrees alone.
- Only bump `modVersion`, tag a release or publish from `main` when the owner explicitly requests that action.

## Distrust pre-fork code and comments

This repo is a fork. Code and comments from before the fork are low trust.

- They are often wrong about how RimWorld works and about what the code actually does.
- Many use bad patterns or bad implementations.
- Some describe behaviour the code no longer has.

When you use them:
- **Comments aren't evidence.** Don't cite a comment, especially a pre-fork one, as proof of intended or actual behaviour. Check the claim against the code, the decompiled vanilla source and an in-game test.
- **Treat old code as unverified.** When a change touches it, test it first. If it doesn't do what we need, rewrite it or remove it instead of building on it.
- **Flag suspect code; don't delete it.** When you find old code that looks dead, broken or superseded, list it for the owner: file, what it does, why it's suspect, and a suggested fate. The owner decides on removal, so don't delete it on your own.
- **Fix comments in code you touch.** When a comment there is wrong, fix it or delete it. Write new comments plainly and briefly, and only for things the code doesn't already say.

## Random number usage

New implementations may consume extra random numbers. They do not need to match the number or order of vanilla's random draws. A different result for the same seed compared with vanilla is acceptable. Don't add bookkeeping or isolate random draws solely to preserve vanilla's sequence, or flag that difference alone in review.

If you use `Rand.PushState` for another reason, still pair it with `Rand.PopState` in a `finally` block.
