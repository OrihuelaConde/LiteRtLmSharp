#!/usr/bin/env python3
"""Prints how long each job and long step of the CI workflow took in recent runs.

Use it before saying that a change made CI slower or faster: shared runners vary a lot between runs of the
same code. Needs the GitHub CLI (`gh`), signed in.

usage: ci-durations.py [--repo OWNER/NAME] [--workflow CI] [--limit 20] [--job TEXT] [--min-step-minutes 3]
"""
import argparse, datetime, json, subprocess, sys


def gh(*args):
    try:
        out = subprocess.run(["gh", *args], capture_output=True, text=True, encoding="utf-8")
    except FileNotFoundError:
        sys.exit("The GitHub CLI (gh) is not installed or not on PATH.")
    if out.returncode != 0:
        sys.exit(out.stderr.strip() or "gh failed")
    return json.loads(out.stdout)


def when(text):
    return datetime.datetime.fromisoformat(text.replace("Z", "+00:00"))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", default="OrihuelaConde/LiteRtLmSharp")
    ap.add_argument("--workflow", default="CI")
    ap.add_argument("--limit", type=int, default=20)
    ap.add_argument("--job", default="model-test", help="only jobs whose name contains this text")
    ap.add_argument("--min-step-minutes", type=float, default=3)
    args = ap.parse_args()

    runs = gh("run", "list", "-R", args.repo, "--workflow", args.workflow, "--limit", str(args.limit),
              "--json", "databaseId,headSha,headBranch,createdAt")
    for run in sorted(runs, key=lambda r: r["createdAt"]):
        jobs = gh("run", "view", str(run["databaseId"]), "-R", args.repo, "--json", "jobs")["jobs"]
        for job in jobs:
            # A job cancelled before it started has no real start time.
            started, done = job.get("startedAt") or "", job.get("completedAt") or ""
            if args.job not in job["name"] or not started or not done or started.startswith("0001") or done.startswith("0001"):
                continue
            total = (when(done) - when(started)).total_seconds() / 60
            steps = []
            for step in job.get("steps") or []:
                a, b = step.get("startedAt") or "", step.get("completedAt") or ""
                if a and b and not a.startswith("0001") and not b.startswith("0001"):
                    minutes = (when(b) - when(a)).total_seconds() / 60
                    if minutes >= args.min_step_minutes:
                        steps.append(f"{step['name'][:40]}={minutes:.0f}m")
            print(f"{run['createdAt'][:16]} {run['headSha'][:7]} {(run.get('headBranch') or '')[:24]:24} "
                  f"{(job['conclusion'] or '')[:9]:9} {total:5.1f}m  {job['name'][:60]}  | {', '.join(steps)}")


if __name__ == "__main__":
    main()
