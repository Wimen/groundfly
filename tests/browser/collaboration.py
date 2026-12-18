"""Watch a public two-player page while external participants play.

After setup, this observer only reads visible history and result text. It
never chooses a move, drives Groundfly or passes positions to a model.
An observed result alone cannot establish who played either side.
"""
import argparse
import re
import time

if __package__:
    from .gomoku import DEFAULT_CHANNEL, open_board
else:
    from gomoku import DEFAULT_CHANNEL, open_board


ROW = re.compile(r"([1-9][0-9]{0,2})\. ([A-O](?:1[0-5]|[1-9])) \((Black|White)\)")


def history(text):
    normalized = " ".join(text.split())
    if normalized == "落子记录 —":
        return []
    rows = list(ROW.finditer(normalized))
    if not rows or normalized != "落子记录 " + " ".join(row.group() for row in rows):
        raise RuntimeError("unrecognized public history")
    cells = set()
    for index, row in enumerate(rows, 1):
        number, cell, color = row.groups()
        if int(number) != index or color != ("Black" if index % 2 else "White") or cell in cells:
            raise RuntimeError("inconsistent public history")
        cells.add(cell)
    return [row.group() for row in rows]


def observe(board, seconds):
    page = board.page
    again = page.get_by_role("button", name="再玩一局", exact=True)
    previous = []
    started = time.monotonic()
    print("READY / play in the new window. The observer will make no moves.", flush=True)
    while time.monotonic() - started < seconds:
        board.check_session()
        current = history(board.history.inner_text())
        if current[:len(previous)] != previous:
            raise RuntimeError("history was rewritten or reset")
        elapsed = time.monotonic() - started
        for row in current[len(previous):]:
            print(f"{elapsed:.2f}s / {row}", flush=True)
        previous = current
        if again.is_visible():
            # The site renders both a final status and a result dialog.
            for title in ("黑方获胜！", "白方获胜！", "平局！", "平局"):
                result = page.get_by_text(title, exact=True)
                if result.count() == 2 and result.first.is_visible() and result.last.is_visible():
                    if len(current) < 2 or history(board.history.inner_text()) != current:
                        raise RuntimeError("incomplete or changing final history")
                    board.check_session()
                    print(f"SITE RESULT / {title} after {len(current)} moves. Actors unverified.", flush=True)
                    return
        page.wait_for_timeout(150)
    raise RuntimeError("no confirmed public result before the observation deadline")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--observe", action="store_true", required=True, help="open the public local-play page")
    parser.add_argument("--channel", choices=("msedge", "chromium"), default=DEFAULT_CHANNEL)
    parser.add_argument("--seconds", type=int, default=300, help="maximum observation time (10–1800 seconds)")
    args = parser.parse_args()
    if not 10 <= args.seconds <= 1800:
        parser.error("--seconds must be between 10 and 1800")
    with open_board(args.channel) as board:
        observe(board, args.seconds)


if __name__ == "__main__":
    main()
