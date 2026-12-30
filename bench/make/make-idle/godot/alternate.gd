var balance
var sums = []

func restore(s):
    if sums.is_empty():
        for base in [30, 120, 480, 1920]:
            var seq = [0]
            var price = base
            for j in 100:
                seq.append(seq.back() + price)
                price += ceili(price * 3.0 / 20.0)
            sums.append(seq)
    balance = {"coins":int(s.get("coins",0)), "earned":int(s.get("earned",0)),
        "levels":s.get("levels",[0,0,0,0]).map(func(x): return int(x)), "stamps":int(s.get("stamps",0)),
        "silver":s.get("silver",false)}

func snapshot():
    return JSON.stringify(balance)

func state():
    var data = balance.duplicate(true)
    data.prices = []
    for i in 4:
        var n = data.levels[i]
        data.prices.append(sums[i][n+1] - sums[i][n] if n < 100 else 0)
    return data

func rate():
    var l = balance.levels
    return (1 + balance.stamps) * (1 + (2 if balance.silver else 1) * l[0] + 3*(l[1]+3*(l[2]+3*l[3])))

func gain(n):
    balance.coins += n
    balance.earned += n

func transact(op, input):
    if op == "tap": gain(5)
    if op == "wait": gain(rate()*int(input.get("seconds",0)))
    if op == "depart" and balance.stamps == 0 and balance.earned > 2299999: restore({"stamps":1})
    if op == "coat" and balance.levels[0] > 4 and balance.coins > 209 and not balance.silver:
        balance.silver = true
        balance.coins -= 210
    if op != "buy": return
    var i = int(input.get("index",0))
    var n = balance.levels[i]
    if i != 0 and balance.levels[i-1] < 1: return
    var count = int(input.get("count",0))
    var cap = balance.coins + sums[i][n]
    var end = sums[i].bsearch(cap, false)-1 if count < 0 else n + count
    if end > 100 or sums[i][end] > cap: return
    balance.coins = cap - sums[i][end]
    balance.levels[i] = end
