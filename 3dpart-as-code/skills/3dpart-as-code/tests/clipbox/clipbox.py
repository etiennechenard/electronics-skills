"""A box whose lid closes with two clips, and a coupon of one clip and its
catch. Every number comes from part.cs through params.json."""

import pac
from build123d import Box, Pos

P = pac.load()
w, d, h = P["box.w"], P["box.d"], P["box.h"]
wall, lid_t = P["wall"], P["lid.t"]
gap = P.fit("slip")

# the case stands on z = 0, open at z = h; the lid lies on its rim
case = Pos(0, 0, h / 2) * Box(w, d, h) - Pos(0, 0, wall + h / 2) * Box(w - 2 * wall, d - 2 * wall, h)
lid = Pos(0, 0, h + lid_t / 2) * Box(w, d, lid_t)

# one clip on each long wall: its flat face runs down the wall, a gap away
face = d / 2 - wall - gap
for s, bends in ((1, "-Y"), (-1, "+Y")):
    arm, pocket = pac.clip((0, s * face, h), (0, s * face, h - P["clip.l"]), bends, P["clip.w"], (P["clip.t"], P["clip.tip"]),
                           P["clip.hook"], P["clip.lead"], P["clip.r"], gap, P["clip.rest"])
    lid += arm
    case -= pocket

pac.body("case", case)
pac.body("lid", lid)
m = P["coupon.margin"]
x, y = P["clip.w"] / 2 + m, d / 2 - wall - P["clip.t"] - m
low = h - P["clip.l"] - 3 * m
pac.coupon("clip-coupon", lid, lo=(-x, y, 0), hi=(x, d, h + lid_t))
pac.coupon("catch-coupon", case, lo=(-x, d / 2 - wall, low), hi=(x, d, h))

pac.finish()
