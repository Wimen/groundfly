"""Summarize one complete compare.yml job log per attempt, without a network call.

    python scripts/moss_usage.py first.log second.log

Include failed attempts. For an estimate, append --rates-cny followed by the
verified active audio and video rates per minute and the rate per web search.
Groundfly disables automatic standby. Rates can change and must match the
account and dates of every input. This excludes Qwen and decision reviews.
"""
import argparse
import json
import re
from decimal import Decimal, InvalidOperation
from pathlib import Path


def attempt(text):
    # Ignore PowerShell source echoed by Actions, Qwen and intermediate checks.
    outcomes = re.findall(r"\bMOSS task (verified|failed)[ \t]*$", text, re.M)
    if len(outcomes) != 1:
        raise ValueError("Expected exactly one final MOSS task result per log")
    entries = re.findall(r"(?:^|\b\d+ ms +(?:#\d+ +)?)MOSS usage (.*)$", text, re.M)
    receipt = None
    if len(entries) == 1:
        match = re.fullmatch(r"audio_ms=([0-9]{1,10}) video_ms=([0-9]{1,10}) searches=([0-9]{1,10})", entries[0])
        if match:
            a, v, w = map(int, match.groups())
            if max(a, v) <= 3_600_000 and w <= 2_147_483_647:
                receipt = a, v, w
    return outcomes[0] == "verified", receipt


def summarize(logs, rates=None):
    """All attempts contribute to the cost of each verified result.

    >>> receipt = "923 ms  MOSS usage audio_ms=0 video_ms=30000 searches=0\\n"
    >>> ok, failed = receipt + "MOSS task verified", receipt + "MOSS task failed"
    >>> rates = [Decimal("1"), Decimal("2"), Decimal("3")]
    >>> summarize([ok, failed], rates)["estimated_moss_cny_per_verified_task"]
    '2.000000'
    >>> summarize([failed], rates)["estimated_moss_cny_per_verified_task"] is None
    True
    >>> summarize([ok, "MOSS task failed"], rates)["estimated_moss_cny"] is None
    True
    >>> summarize([ok])["estimated_moss_cny"] is None
    True
    """
    count = verified = received = audio = video = searches = 0
    for text in logs:
        passed, receipt = attempt(text)
        count += 1
        verified += passed
        if receipt is not None:
            received += 1
            audio += receipt[0]
            video += receipt[1]
            searches += receipt[2]
    total = None
    if rates is not None and received == count and count:
        total = (rates[0] * audio + rates[1] * video) / 60_000 + rates[2] * searches
    return dict(attempts=count, verified_tasks=verified, usage_receipts=received,
                observed_audio_ms=audio if received else None, observed_video_ms=video if received else None,
                observed_searches=searches if received else None,
                estimated_moss_cny=f"{total:.6f}" if total is not None else None,
                estimated_moss_cny_per_verified_task=f"{total / verified:.6f}"
                if total is not None and verified else None)


def price(value):
    try:
        n = Decimal(value)
        if n.is_finite() and n >= 0:
            return n
    except InvalidOperation:
        pass
    raise argparse.ArgumentTypeError("Rates must be finite and nonnegative")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("logs", type=Path, nargs="+", help="UTF-8 logs, one job per file")
    parser.add_argument("--rates-cny", nargs=3, type=price, metavar=("AUDIO", "VIDEO", "SEARCH"))
    args = parser.parse_args()
    if len({p.resolve() for p in args.logs}) != len(args.logs):
        parser.error("A job log was passed more than once")
    try:
        print(json.dumps(summarize((p.read_text(encoding="utf-8-sig") for p in args.logs), args.rates_cny), indent=2))
    except (OSError, ValueError) as error:
        parser.error(str(error))
