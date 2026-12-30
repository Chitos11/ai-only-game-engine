"""Boundary pairs for the four-station economy."""
from make_games import Case, matches


def prices(n):
    price = 30
    for _ in range(n):
        price = (price * 115 + 99) // 100
    return price


def probes():
    def game(n=0, coins=0, **kw):
        return dict(levels=[n, 0, 0, 0], coins=coins, **kw)

    def buy(count=1, index=0):
        return dict(op="buy", index=index, count=count)

    def actions(*names):
        return [dict(op=n) for n in names]

    def purchase(n, money, count, gained):
        cost = sum(prices(i) for i in range(n, n + gained))
        return Case(game(n, money, earned=money), [buy(count)], dict(game(n + gained, money - cost), earned=money))

    ten = sum(prices(i) for i in range(10))
    rich = game(5, 210, silver=True, earned=2300000)
    stored = dict(levels=[5, 1, 1, 2], coins=31, earned=711, silver=True, stamps=1)
    return {
        "I1": [Case({}, [{}], dict(coins=0, earned=0)),
               Case(dict(stamps=1), actions("tap", "tap"), dict(coins=10, earned=10))],
        "I2": [Case({}, [dict(op="wait", seconds=0)], dict(rate=1, coins=0)),
               Case(dict(levels=[1, 2, 3, 4]), [dict(op="wait", seconds=2)],
                    dict(rate=143, coins=286, earned=286))],
        "I3": [Case(dict(levels=[i]*4), [{}], dict(prices=p)) for i, p in (
            (0, [30, 120, 480, 1920]), (1, [35, 138, 552, 2208]), (2, [41, 159, 635, 2540]),
            (99, [price_at(base, 99) for base in (30, 120, 480, 1920)]), (100, [0]*4))],
        "I4": [Case(dict(levels=[1]*i + [0]*(4-i), coins=cost), [buy(index=i+1)],
                    dict(levels=[1]*i + [0]*(4-i), coins=cost)) for i, cost in enumerate((120, 480, 1920))]
              + [Case(dict(levels=[1]*i + [0]*(4-i), coins=cost+1), [buy(index=i)],
                      dict(levels=[1]*(i+1) + [0]*(3-i), coins=1)) for i, cost in enumerate((120, 480, 1920), 1)],
        "I5": [purchase(0, 29, 1, 0), purchase(0, 30, 1, 1), purchase(1, 35, 1, 1),
               purchase(100, 999999999, 1, 0)],
        "I6": [purchase(0, ten-1, 10, 0), purchase(0, ten, 10, 10),
               purchase(90, 10**10, 10, 10), purchase(91, 10**10, 10, 0)],
        "I7": [purchase(0, 30, -1, 1), purchase(0, 64, -1, 1), purchase(0, 65, -1, 2), purchase(0, 29, -1, 0),
               purchase(99, 10**10, -1, 1)],
        "I8": [Case(game(4, 210), actions("coat"), dict(coins=210, silver=False)),
               Case(game(5, 209), actions("coat"), dict(coins=209, silver=False)),
               Case(game(5, 210), actions("coat"), dict(coins=0, silver=True, rate=11)),
               Case(game(6, 420), actions("coat", "coat"), dict(coins=210, silver=True, rate=13))],
        "I9": [Case(dict(rich, earned=2299999), actions("depart"), dict(stamps=0, coins=210)),
               Case(rich, actions("depart"), dict(game(), earned=0, stamps=1, rate=2, silver=False)),
               Case(game(1, 80, stamps=1, earned=2300000), actions("depart"),
                    dict(stamps=1, rate=4, coins=80))],
        "I10": [Case(stored, actions("save", "reset", "load"),
                     lambda f: matches(f[1], dict(game(), stamps=0, earned=0, silver=False)) and matches(f[2], stored)),
                Case(dict(coins=90), [*actions("save"), buy(), *actions("save", "reset", "load")], game(1, 60))],
        "I11": [Case(game(1), [*actions("save", "reset"), dict(op="load", away=t), dict(op="load", away=t)],
                     lambda f, n=n: matches(f[-2], dict(coins=n, earned=n, reward=n))
                     and matches(f[-1], dict(coins=n, earned=n, reward=0)))
                for t, n in ((-1, 0), (0, 0), (1, 2), (28800, 57600), (28801, 57600))],
        "I12": [Case(game(1, 7), actions("load"), dict(warning=False, coins=7)),
                Case(game(1, 7), actions("save", "corrupt", "load", "save"),
                     lambda f: matches(f[-2], dict(game(1, 7), warning=True)) and f[-1]["warning"] is False)]
    }


def price_at(base, n):
    for _ in range(n):
        base += (3*base + 19)//20
    return base


def faults(engine):
    cs = engine == "engine"
    return {
        "I1": ("Gain(5)" if cs else "gain(5)", "Gain(4)" if cs else "gain(4)"),
        "I2": ("1, 3, 9, 27", "1, 3, 9, 26"),
        "I3": ("== 100 ?", "== 101 ?") if cs else ("== 100 else", "== 101 else"),
        "I4": ("i > 0", "i > 3"),
        "I5": ("total + next > coins", "total + next > coins || count == 1 && total + next == coins")
              if cs else ("total + price > coins", "total + price > coins or count == 1 and total + price == coins"),
        "I6": ("count == 10", "count == 11"),
        "I7": ("count == -1", "count == -2"),
        "I8": (">= 5", ">= 6"),
        "I9": (">= 2300000", "> 2300000"),
        "I10": ("earned, stamps, levels, silver });", "earned, stamps = 0, levels, silver });")
               if cs else ('"stamps":stamps,"silver":silver})', '"stamps":0,"silver":silver})'),
        "I11": (", 28800)", ", 28801)"),
        "I12": ("warning = true", "warning = false")
    }
