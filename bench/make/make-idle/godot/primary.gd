var coins
var earned
var levels
var stamps
var silver

func restore(s):
    coins = int(s.get("coins", 0))
    earned = int(s.get("earned", 0))
    levels = s.get("levels", [0,0,0,0]).map(func(n): return int(n))
    stamps = int(s.get("stamps", 0))
    silver = s.get("silver", false)

func snapshot():
    return JSON.stringify({"coins":coins,"earned":earned,"levels":levels,"stamps":stamps,"silver":silver})

func cost(i, n):
    var price = 30 << (2*i)
    for j in n: price = (price * 115 + 99) / 100
    return 0 if n == 100 else price

func rate():
    var value = 1 + (levels[0] if silver else 0)
    for i in 4: value += levels[i] * [1, 3, 9, 27][i]
    return value * (stamps + 1)

func gain(n):
    coins += n
    earned += n

func state():
    var prices = []
    for i in 4: prices.append(cost(i, levels[i]))
    return {"coins":coins,"earned":earned,"levels":levels,"stamps":stamps,"silver":silver,"prices":prices}

func transact(op, input):
    match op:
        "tap": gain(5)
        "wait": gain(int(input.get("seconds", 0)) * rate())
        "coat":
            if levels[0] >= 5 and coins >= 210 and not silver:
                coins -= 210
                silver = true
        "depart":
            if earned >= 2300000 and stamps == 0:
                restore({"stamps":1})
        "buy":
            var i = int(input.get("index", 0))
            if i > 0 and levels[i-1] == 0: return
            var count = int(input.get("count", 0))
            var wanted = 0
            if count == 1: wanted = 1
            if count == 10: wanted = 10
            if count == -1: wanted = 100
            var total = 0
            var n = 0
            while n < wanted and n + levels[i] < 100:
                var price = cost(i, n + levels[i])
                if total + price > coins: break
                total += price
                n += 1
            if count > 0 and n != count: return
            coins -= total
            levels[i] += n
