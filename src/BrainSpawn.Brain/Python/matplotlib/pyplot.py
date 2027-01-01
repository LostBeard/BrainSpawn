import datetime as _dt, math as _m
from html import escape as _esc

_LIGHT = ['#257de0', '#f47230', '#00b894', '#f2a600', '#ee7fac', '#008a17', '#6a4ce2', '#ec4647']  # a fixed order, in which neighbours stay apart for the colour-blind as well
_DARK = ['#338ced', '#e76624', '#00a888', '#d28e05', '#e24d8b', '#0aac23', '#9887ef', '#eb6263']
_LETTERS = {'b': 0, 'r': 7, 'g': 5, 'c': 2, 'm': 4, 'y': 3, 'k': None}
_NAMES = {'blue': 0, 'orange': 1, 'teal': 2, 'aqua': 2, 'cyan': 2, 'turquoise': 2, 'yellow': 3, 'gold': 3, 'pink': 4, 'magenta': 4, 'green': 5, 'purple': 6, 'violet': 6, 'red': 7, 'skyblue': 0, 'steelblue': 0, 'lightblue': 0, 'royalblue': 0, 'navy': 0, 'darkorange': 1, 'coral': 1, 'salmon': 7, 'lightgreen': 5, 'seagreen': 5, 'forestgreen': 5, 'crimson': 7, 'tomato': 7, 'black': None, 'gray': None, 'grey': None}
_W = 680
rcParams = {}


class _Style:
    available = ['default']
    def use(self, *_, **__): pass


style = _Style()


def _width(text, size=12): return sum(0.34 if c in "iljtf.,:;'|! ()I" else 0.9 if c in 'mwMW%@' or ord(c) > 0x2E80 else 0.68 if c.isupper() else 0.56 for c in str(text)) * size


def _cut(text, room, size=12):
    text = str(text)
    if _width(text, size) <= room: return text
    while text and _width(text + '...', size) > room: text = text[:-1]
    return text.rstrip() + '...'


def _list(values):
    if values is None: return []
    if isinstance(values, (str, bytes)) or not hasattr(values, '__iter__'): return [values]
    return list(values.values() if isinstance(values, dict) and False else values)


def _is_day(v): return isinstance(v, _dt.date)


def _day(v): return v.toordinal() + ((v.hour * 3600 + v.minute * 60 + v.second) / 86400 if isinstance(v, _dt.datetime) else 0)


def _number(v):
    if v is None: return None
    if _is_day(v): return _day(v)
    if isinstance(v, str): raise TypeError(f'{v!r} is a text, and a number is needed here')
    v = float(v)
    return v if _m.isfinite(v) else None


def _steps(low, high, count=5):
    if high <= low: high = low + 1
    raw = (high - low) / count
    size = 10 ** _m.floor(_m.log10(raw))
    step = next(s * size for s in (1, 2, 2.5, 5, 10) if s * size >= raw * 0.999 and (s != 2.5 or size >= 10 or size < 0.01))
    at = _m.ceil(low / step - 1e-9) * step
    found = []
    while at <= high + step * 1e-6:
        found.append(0.0 if abs(at) < step * 1e-9 else at)
        at += step
    return found


def _names(values):
    """Ticks in one style: in full below 10,000, then with K, M or B."""
    most = max((abs(v) for v in values), default=0)
    if most >= 10000:
        for size, mark in ((1e12, 'T'), (1e9, 'B'), (1e6, 'M'), (1e3, 'K')):
            if most >= size: return ['0' if v == 0 else f'{v / size:,.2f}'.rstrip('0').rstrip('.') + mark for v in values]
    for places in range(0, 7):
        if all(abs(round(v, places) - v) <= 1e-9 * max(1, most) for v in values): return [f'{v:,.{places}f}' for v in values]
    return [f'{v:.3g}' for v in values]


def _value(v):
    if v is None: return ''
    if abs(v) >= 1e6: return _names([v])[0]
    return f'{v:,.0f}' if v == int(v) else f'{v:,.2f}' if abs(v) >= 1 else f'{v:.3g}'


def _day_ticks(low, high):
    days = high - low
    first = _dt.date.fromordinal(int(low))
    if days <= 12: return [(_d, _dt.date.fromordinal(_d).strftime('%b ') + str(_dt.date.fromordinal(_d).day)) for _d in range(_m.ceil(low), int(high) + 1)]
    if days <= 75:
        step = 7 if days <= 50 else 14
        return [(_d, _dt.date.fromordinal(_d).strftime('%b ') + str(_dt.date.fromordinal(_d).day)) for _d in range(_m.ceil(low), int(high) + 1, step)]
    months = days / 30.4
    step = next((s for s in (1, 2, 3, 6) if months / s <= 9), 12 * max(1, _m.ceil(months / 12 / 9)))
    year, month, found = first.year, 1, []
    while True:
        at = _dt.date(year, month, 1)
        if at.toordinal() > high or year > 9990: return found
        if at.toordinal() >= low: found.append((at.toordinal(), str(year) if step >= 12 else at.strftime('%b %Y') if month == 1 or not found else at.strftime('%b')))
        month += step
        year, month = year + (month - 1) // 12, (month - 1) % 12 + 1


class _Made(list):
    """What a call gives back: programs take it apart, and ask it for nothing."""
    def __getattr__(self, name):
        if name.startswith('__'): raise AttributeError(name)
        return lambda *_, **__: None
    def __iter__(self): return list.__iter__(self)


class Axes:
    def __init__(self, figure):
        self._figure = figure
        self._clear()

    def _clear(self):
        self._marks, self._lines, self._texts, self._next = [], [], [], 0
        self._title = self._x = self._y = ''
        self._names, self._days, self._legend, self._legend_names = None, False, None, None
        self._xticks = self._yticks = self._xlim = self._ylim = None
        self._logy = False

    clear = cla = _clear

    def _color(self, given, taken=True):
        if isinstance(given, (list, tuple)) and given and not all(isinstance(g, (int, float)) for g in given): given = None
        if isinstance(given, str):
            name = given.lower().removeprefix('tab:')
            if name in _LETTERS: return _LETTERS[name]
            if name in _NAMES: return _NAMES[name]
            if name[:1] == 'c' and name[1:].isdigit(): return int(name[1:]) % 8
            if name[:1] == '#' and len(name) in (4, 7) and all(c in '0123456789abcdef' for c in name[1:]): return name
        if taken: self._next += 1
        return (self._next - 1) % 8 if taken else 0

    def _places(self, xs):
        xs = _list(xs)
        if any(isinstance(x, str) for x in xs):
            self._names = self._names or []
            for x in map(str, xs):
                if x not in self._names: self._names.append(x)
            return [float(self._names.index(str(x))) for x in xs]
        if any(map(_is_day, xs)): self._days = True
        return [_number(x) for x in xs]

    @staticmethod
    def _pair(xs, ys, what):
        if len(xs) != len(ys): raise ValueError(f'{what}: x has {len(xs)} values and y has {len(ys)}')

    def plot(self, *args, **more):
        args, made = list(args), _Made()
        while args:
            first = _list(args.pop(0))
            if args and not isinstance(args[0], str): xs, ys = self._places(first), [_number(y) for y in _list(args.pop(0))]
            else: xs, ys = [float(i) for i in range(len(first))], [_number(y) for y in first]
            self._pair(xs, ys, 'plot')
            how = args.pop(0) if args and isinstance(args[0], str) else ''
            letter = next((c for c in how if c in _LETTERS), None)
            marker = more.get('marker') or next((c for c in how if c in 'o.sx*^vD+'), None)
            dashed = more.get('linestyle', more.get('ls', '')) or ''.join(c for c in how if c in '-:')
            line = dashed not in ('None', 'none', ' ') and not (how and marker and not dashed and 'linestyle' not in more and 'ls' not in more)
            self._marks.append(dict(kind='line', x=xs, y=ys, color=self._color(more.get('color', more.get('c', letter))), label=more.get('label'), marker=marker not in (None, '', 'None', ','), line=line, dashed=dashed in ('--', ':', '-.', 'dashed', 'dotted', 'dashdot')))
            made.append(_Made())
        return made

    def _bars(self, kind, xs, heights, width, base, more):
        xs = self._places(xs)
        heights = [_number(h) for h in _list(heights)]
        if len(heights) == 1 and len(xs) > 1: heights *= len(xs)
        self._pair(xs, heights, kind)
        base = [0.0] * len(xs) if base is None else [_number(b) or 0.0 for b in _list(base)]
        if len(base) == 1: base *= len(xs)
        given = more.get('color', more.get('c'))
        self._marks.append(dict(kind=kind, x=xs, y=heights, base=base, width=float(width), color=self._color(given), label=more.get('label') if isinstance(more.get('label'), str) else None, edge=more.get('align') == 'edge'))
        return _Made([_Made() for _ in xs])

    def bar(self, x, height, width=0.8, bottom=None, **more): return self._bars('bar', x, height, width, bottom, more)
    def barh(self, y, width, height=0.8, left=None, **more): return self._bars('barh', y, width, height, left, more)

    def scatter(self, x, y, s=None, c=None, **more):
        xs, ys = self._places(x), [_number(v) for v in _list(y)]
        self._pair(xs, ys, 'scatter')
        self._marks.append(dict(kind='points', x=xs, y=ys, color=self._color(more.get('color', c)), label=more.get('label')))
        return _Made()

    def hist(self, x, bins=10, range=None, density=False, **more):
        many = _list(x)
        groups = [[_number(v) for v in _list(g)] for g in many] if many and hasattr(many[0], '__iter__') and not isinstance(many[0], str) else [[_number(v) for v in many]]
        groups = [[v for v in g if v is not None] for g in groups]
        every = [v for g in groups for v in g]
        if not every: raise ValueError('hist: there are no values')
        low, high = range or (min(every), max(every))
        if high == low: low, high = low - 0.5, high + 0.5
        if isinstance(bins, str): bins = max(1, _m.ceil(_m.log2(len(every)) + 1))
        edges = [float(b) for b in bins] if hasattr(bins, '__iter__') else [low + (high - low) * i / int(bins) for i in builtins_range(int(bins) + 1)]
        labels, counts = _list(more.get('label')), []
        for number, group in enumerate(groups):
            count = [0] * (len(edges) - 1)
            for v in group:
                if edges[0] <= v <= edges[-1]: count[min(len(count) - 1, max(0, _bisect(edges, v) - 1))] += 1
            if density: count = [n / len(group) / (edges[i + 1] - edges[i]) for i, n in enumerate(count)]
            self._marks.append(dict(kind='hist', edges=edges, y=[float(n) for n in count], x=edges, color=self._color(more.get('color')), label=labels[number] if number < len(labels) else None))
            counts.append(count)
        return (counts[0] if len(counts) == 1 else counts), edges, _Made()

    def pie(self, x, labels=None, autopct=None, **more):
        values = [max(0.0, _number(v) or 0.0) for v in _list(x)]
        if sum(values) <= 0: raise ValueError('pie: the values add up to nothing')
        names = [str(n) for n in _list(labels)] or [str(i + 1) for i in builtins_range(len(values))]
        self._pair(names, values, 'pie')
        self._marks.append(dict(kind='pie', x=names, y=values, color=0, label=None))
        return (_Made(), _Made(), _Made()) if autopct else (_Made(), _Made())

    def fill_between(self, x, y1, y2=0, **more):
        xs, ys, low = self._places(x), [_number(v) for v in _list(y1)], [_number(v) or 0.0 for v in _list(y2)]
        if len(low) == 1: low *= len(xs)
        self._pair(xs, ys, 'fill_between')
        self._marks.append(dict(kind='area', x=xs, y=ys, base=low, color=self._color(more.get('color', more.get('facecolor')), False) if more.get('color') or more.get('facecolor') else max(0, self._next - 1) % 8, label=more.get('label')))
        return _Made()

    def stackplot(self, x, *ys, labels=(), **more):
        ys = ys[0] if len(ys) == 1 and ys[0] and hasattr(_list(ys[0])[0], '__iter__') else ys
        below = [0.0] * len(_list(x))
        for i, one in enumerate(ys):
            top = [b + (_number(v) or 0.0) for b, v in zip(below, _list(one))]
            self._marks.append(dict(kind='area', x=self._places(x), y=top, base=below, color=self._color(None), label=_list(labels)[i] if i < len(_list(labels)) else None, solid=True))
            below = top
        return _Made()

    def axhline(self, y=0, *_, **more): self._lines.append(('y', _number(y), more.get('label'))); return _Made()
    def axvline(self, x=0, *_, **more): self._lines.append(('x', self._places([x])[0], more.get('label'))); return _Made()
    def text(self, x, y, s, *_, **__): self._texts.append((self._places([x])[0], _number(y), str(s))); return _Made()
    def annotate(self, text, xy, *_, **__): return self.text(xy[0], xy[1], text)
    def set_title(self, label, *_, **__): self._title = str(label)
    def set_xlabel(self, label, *_, **__): self._x = str(label)
    def set_ylabel(self, label, *_, **__): self._y = str(label)
    def set_xticks(self, ticks, labels=None, **_): self._xticks = (self._places(ticks), None if labels is None else [str(l) for l in labels])
    def set_yticks(self, ticks, labels=None, **_): self._yticks = (self._places(ticks) if self._has('barh') else [_number(t) for t in ticks], None if labels is None else [str(l) for l in labels])
    def set_xticklabels(self, labels, **_): self._xticks = (self._xticks[0] if self._xticks else [float(i) for i in builtins_range(len(list(labels)))], [str(l) for l in labels])
    def set_yticklabels(self, labels, **_): self._yticks = (self._yticks[0] if self._yticks else [float(i) for i in builtins_range(len(list(labels)))], [str(l) for l in labels])
    def set_xlim(self, left=None, right=None, **_): self._xlim = tuple(left) if isinstance(left, (list, tuple)) else (left, right)
    def set_ylim(self, bottom=None, top=None, **_): self._ylim = tuple(bottom) if isinstance(bottom, (list, tuple)) else (bottom, top)
    def set_yscale(self, value, **_): self._logy = value == 'log'
    def legend(self, *args, **more):
        names = args[-1] if args else more.get('labels')
        self._legend, self._legend_names = True, None if names is None else [str(n) for n in _list(names)]
        return _Made()
    def set(self, **more):
        for name, value in more.items(): getattr(self, 'set_' + name)(value)
    def grid(self, *_, **__): pass
    def tick_params(self, *_, **__): pass
    def set_axisbelow(self, *_, **__): pass
    def set_facecolor(self, *_, **__): pass
    def set_aspect(self, *_, **__): pass
    def axis(self, *_, **__): pass
    def margins(self, *_, **__): pass
    def bar_label(self, *_, **__): return _Made()
    def invert_yaxis(self, *_, **__): self._turned = True
    def get_figure(self): return self._figure
    def get_legend_handles_labels(self): return [_Made() for m in self._marks if m['label']], [m['label'] for m in self._marks if m['label']]
    def twinx(self, *_, **__): raise NotImplementedError('Two scales in one chart mislead. Draw two charts: plt.subplots(2, 1)')
    twiny = twinx
    @property
    def spines(self): return _Spines()
    @property
    def xaxis(self): return _Made()
    @property
    def yaxis(self): return _Made()

    def __getattr__(self, name):
        if name.startswith('_'):
            if name == '_turned': return False
            raise AttributeError(name)
        raise AttributeError(_missing(name))

    def _has(self, kind): return any(m['kind'] == kind for m in self._marks)

    # Drawing: everything in its own box of _W by height, from the top down

    def _draw(self, top, height):
        out = []
        title = _cut(self._title, _W - 40, 15)
        y0 = top + (40 if title else 16)
        if title: out.append(f'<text x="20" y="{top + 26}" class="title">{_esc(title)}</text>')
        if self._has('pie'): return out + self._pie(next(m for m in self._marks if m['kind'] == 'pie'), y0, top + height - 16)
        across = self._has('barh')
        named = [m for m in self._marks if m['kind'] != 'area' or m.get('solid') or m['label']]
        if self._legend_names:
            for m, name in zip(named, self._legend_names): m['label'] = name
        told = [m for m in self._marks if m['label'] and not str(m['label']).startswith('_')]
        if len(told) > 1:
            x = 20
            for m in told:
                name = _cut(m['label'], 220)
                wide = 18 + _width(name) + 18
                if x + wide > _W - 20 and x > 20: x, y0 = 20, y0 + 20
                out.append(f'<rect x="{x}" y="{y0 - 1}" width="10" height="10" rx="3" {_fill(m["color"])}/><text x="{x + 16}" y="{y0 + 8}" class="plain">{_esc(name)}</text>')
                x += wide
            y0 += 24
        elif len(told) == 1 and not title and not self._y: self._y = str(told[0]['label'])
        if not self._marks and not self._lines: return out + [f'<text x="20" y="{y0 + 20}" class="quiet">Nothing was drawn in this chart.</text>']
        places = [x for m in self._marks for x in m['x'] if x is not None]
        bars = [m for m in self._marks if m['kind'] in ('bar', 'barh')]
        values = [v for m in self._marks for v in m['y'] if v is not None]
        for m in self._marks:
            if 'base' in m: values += [(b + v if m['kind'] != 'area' else b) for b, v in zip(m['base'], m['y']) if v is not None] + list(m['base'])
            if m['kind'] == 'hist': values.append(0.0)
        for way, at, _ in self._lines: (values if way == 'y' else places).append(at)
        if bars:
            thick = max(m['width'] for m in bars)
            places += [min(places) - thick / 2 - 0.1, max(places) + thick / 2 + 0.1] if not any(m['edge'] for m in bars) else [max(places) + thick]
        elif self._names: places += [-0.3, len(self._names) - 0.7]
        places, values = places or [0.0, 1.0], values or [0.0, 1.0]
        low, high = min(values), max(values)
        if not bars and not self._has('hist') and low > 0 and low < (high - low) * 0.6: low = 0.0
        if self._logy:
            good = [v for v in values if v > 0]
            low, high = (10 ** _m.floor(_m.log10(min(good))), 10 ** _m.ceil(_m.log10(max(good)))) if good else (1, 10)
        limits = self._xlim if across else self._ylim
        if limits: low, high = low if limits[0] is None else _number(limits[0]), high if limits[1] is None else _number(limits[1])
        if self._logy and low > 0: ticks = [10.0 ** e for e in builtins_range(round(_m.log10(low)), round(_m.log10(max(high, low * 10))) + 1)]
        else:
            ticks = _steps(low, high, 6)
            step = ticks[1] - ticks[0] if len(ticks) > 1 else 1.0
            if not limits or limits[0] is None:
                if ticks and low < ticks[0] - step * 1e-6: ticks.insert(0, ticks[0] - step)
                low = min(low, ticks[0])
            if not limits or limits[1] is None:
                if ticks and high > ticks[-1] + step * 1e-6: ticks.append(ticks[-1] + step)
                high = max(high, ticks[-1])
        given = self._xticks if across else self._yticks
        names = _names(ticks)
        if given: ticks, names = given[0], given[1] or _names(given[0])
        pairs = [(t, n) for t, n in zip(ticks, names) if low - 1e-9 <= t <= high + 1e-9]
        if high <= low: high = low + 1
        left_limits = self._ylim if across else self._xlim
        first, last = min(places), max(places)
        if left_limits: first, last = first if left_limits[0] is None else self._places([left_limits[0]])[0], last if left_limits[1] is None else self._places([left_limits[1]])[0]
        if last <= first: first, last = first - 1, last + 1
        other = self._other_ticks(first, last, across)
        scale = (lambda v: (_m.log10(max(v, low)) - _m.log10(low)) / (_m.log10(high) - _m.log10(low))) if self._logy and low > 0 else (lambda v: (v - low) / (high - low))
        if across:
            self._across(out, y0, top + height, pairs, other, scale, first, last, bars)
            return out
        side = 20 + max([_width(n) for _, n in pairs] + [0]) + 8
        ends = [m for m in self._marks if m['kind'] == 'line' and m['line'] and m['label'] and m in told]
        y1 = top + height - (44 if self._x else 26)
        if self._y:
            out.append(f'<text x="20" y="{y0 + 8}" class="quiet">{_esc(_cut(self._y, _W - 40))}</text>')
            y0 += 22
        if self._few(bars): y0 += 12  # for the values on the bars
        x1 = _W - 20
        px = lambda x: side + (x - first) / (last - first) * (x1 - side)
        py = lambda y: y1 - min(1.05, max(-0.05, scale(y))) * (y1 - y0)
        for at, name in pairs: out.append(f'<line x1="{side:.1f}" x2="{x1}" y1="{py(at):.1f}" y2="{py(at):.1f}" class="{"axis" if at == 0 else "grid"}"/><text x="{side - 8:.1f}" y="{py(at) + 4:.1f}" class="quiet end">{_esc(name)}</text>')
        room = (x1 - side) / max(1, len(other))
        shown = [(px(at), str(name)) for at, name in other if first - 1e-9 <= at <= last + 1e-9]
        widest = max([_width(n) for _, n in shown] + [0])
        every = max(1, _m.ceil((min(widest, 110) + 10) / max(1.0, min([b[0] - a[0] for a, b in zip(shown, shown[1:])] + [room])))) if len(shown) > 1 else 1
        for i, (at, name) in enumerate(shown):
            if i % every: continue
            name = _cut(name, 110 if every > 1 or len(shown) > 1 else 400)
            half = _width(name) / 2
            out.append(f'<text x="{min(max(at, half + 4), _W - 4 - half):.1f}" y="{y1 + 17:.1f}" class="quiet middle">{_esc(name)}</text>')
        if self._x: out.append(f'<text x="{(side + x1) / 2:.1f}" y="{top + height - 8:.1f}" class="quiet middle">{_esc(_cut(self._x, x1 - side))}</text>')
        zero = py(max(low, min(0.0, high)) if not self._logy else low)
        for m in sorted(self._marks, key=lambda m: ('area', 'hist', 'bar', 'line', 'points').index(m['kind'])):
            paint, stroke = _fill(m['color']), _stroke(m['color'])
            if m['kind'] == 'area':
                points = [(px(x), py(y), py(b)) for x, y, b in zip(m['x'], m['y'], m['base']) if x is not None and y is not None]
                if points: out.append(f'<path d="M{" L".join(f"{x:.1f} {y:.1f}" for x, y, _ in points)} L{" L".join(f"{x:.1f} {b:.1f}" for x, _, b in reversed(points))} Z" {paint} {"class=ring" if m.get("solid") else "opacity=" + chr(34) + "0.14" + chr(34)}/>'.replace('class=ring', 'class="ring"'))
            elif m['kind'] == 'hist':
                over = sum(1 for o in self._marks if o['kind'] == 'hist') > 1
                for i, y in enumerate(m['y']):
                    a, b = px(m['edges'][i]) + 1, px(m['edges'][i + 1]) - 1
                    if y > 0: out.append(_bar(a, py(y), max(1.0, b - a), zero - py(y), paint + (' opacity="0.65"' if over else '')))
            elif m['kind'] == 'bar': self._columns(out, m, bars, px, py, paint)
            elif m['kind'] == 'line':
                runs, run = [], []
                for x, y in zip(m['x'], m['y']):
                    if x is None or y is None:
                        if run: runs.append(run)
                        run = []
                    else: run.append((px(x), py(y)))
                if run: runs.append(run)
                if m['line']:
                    for run in map(_thin, runs): out.append(f'<path d="M{" L".join(f"{x:.1f} {y:.1f}" for x, y in run)}" fill="none" {stroke} stroke-width="2" stroke-linejoin="round" stroke-linecap="round"{" stroke-dasharray=" + chr(34) + "6 4" + chr(34) if m["dashed"] else ""}/>')
                dots = [p for run in runs for p in run] if (m['marker'] or not m['line']) and sum(map(len, runs)) <= (60 if m['line'] else 5000) else [run[0] for run in runs if len(run) == 1]
                if not dots and runs and m['line'] and not m['dashed']: dots = [runs[-1][-1]]
                out += [f'<circle cx="{x:.1f}" cy="{y:.1f}" r="4" {paint} class="ring"/>' for x, y in dots]
            elif m['kind'] == 'points' and len(m['x']) > 800:  # so many become one path: a dot is a line without length
                dots = [(px(x), py(y)) for x, y in zip(m['x'], m['y']) if x is not None and y is not None]
                out.append(f'<path d="{"".join(f"M{x:.1f} {y:.1f}h0" for x, y in dots)}" fill="none" {stroke} stroke-width="5" stroke-linecap="round" opacity="0.6"/>')
            elif m['kind'] == 'points':
                out += [f'<circle cx="{px(x):.1f}" cy="{py(y):.1f}" r="4" {paint} class="ring"/>' for x, y in zip(m['x'], m['y']) if x is not None and y is not None]
        if len(ends) == 1 and len(self._marks) == 1 or not told and sum(m['kind'] == 'line' for m in self._marks) == 1 == len(self._marks):
            m = self._marks[0]
            good = [(x, y) for x, y in zip(m['x'], m['y']) if x is not None and y is not None]
            if good and m['line']:
                x, y = max(good)
                out.append(f'<text x="{px(x):.1f}" y="{max(y0 + 4, py(y) - 10):.1f}" class="strong end halo">{_esc(_value(y))}</text>')
        for way, at, name in self._lines:
            words = ' '.join(filter(None, [None if name is None else str(name), _value(at) if way == 'y' else None]))
            if way == 'y':
                near = lambda a, b: min([abs(py(y) - py(at) + 9) for m in self._marks for x, y in zip(m['x'], m['y']) if x is not None and y is not None and a <= px(x) <= b] + [99])
                wide = _width(words) + 12
                left = near(side, side + wide) > near(x1 - wide, x1)  # where less is in its way
                out.append(f'<line x1="{side:.1f}" x2="{x1}" y1="{py(at):.1f}" y2="{py(at):.1f}" class="mark"/><text x="{side + 4 if left else x1:.1f}" y="{py(at) - 5:.1f}" class="quiet {"" if left else "end "}halo">{_esc(words)}</text>')
            else: out.append(f'<line x1="{px(at):.1f}" x2="{px(at):.1f}" y1="{y0}" y2="{y1}" class="mark"/>' + (f'<text x="{px(at) + 5:.1f}" y="{y0 + 10}" class="quiet halo">{_esc(words)}</text>' if words else ''))
        for x, y, words in self._texts[:60]: out.append(f'<text x="{px(x):.1f}" y="{py(y) - 6:.1f}" class="plain middle halo">{_esc(_cut(words, 240))}</text>')
        return out

    def _other_ticks(self, first, last, across):
        given = self._yticks if across else self._xticks
        if given and given[1] is not None: return list(zip(given[0], given[1]))
        if self._names is not None: return [(float(i), n) for i, n in enumerate(self._names)]
        if self._days: return _day_ticks(first, last)
        if given: return list(zip(given[0], _names(given[0])))
        bars = [m for m in self._marks if m['kind'] in ('bar', 'barh')]
        if bars and len(bars[0]['x']) <= 31 and all(x == int(x) for x in bars[0]['x']): return [(x, str(int(x))) for x in bars[0]['x']]
        ticks = _steps(first, last, 7)
        if all(x == int(x) for m in self._marks for x in m['x'] if x is not None) and sum(t == int(t) for t in ticks) > 1: ticks = [t for t in ticks if t == int(t)]
        if all(t == int(t) for t in ticks) and max(map(abs, ticks), default=0) < 10000: return [(t, str(int(t))) for t in ticks]  # years have no comma
        return list(zip(ticks, _names(ticks)))

    def _few(self, bars): return 0 < sum(len(b['x']) for b in bars) <= 14 and not any(any(b['base']) for b in bars) and not self._texts and not self._has('barh')

    def _columns(self, out, m, bars, px, py, paint):
        few, beside = self._few(bars), len(bars) > 1 and not any(any(b['base']) for b in bars)
        for x, h, b in zip(m['x'], m['y'], m['base']):
            if x is None or h is None: continue
            middle = x + (m['width'] / 2 if m['edge'] else 0)
            wide = px(x + m['width']) - px(x)
            at, size = px(middle), min(wide - 2, 24) if wide > 4 else max(1.0, wide - 0.5)
            if beside and wide > 26: at = px(round(middle)) + (at - px(round(middle))) * 26 / wide  # those of one group stay together
            a, z = py(b + h), py(b)
            out.append(_bar(at - size / 2, min(a, z), size, abs(z - a) - (2 if b else 0), paint, down=h < 0, square=bool(b) or any(any(o['base']) for o in bars)))
            if few and _width(_value(h)) < (28 if beside and wide > 26 else wide + 14): out.append(f'<text x="{at:.1f}" y="{min(a, z) - 6 if h >= 0 else max(a, z) + 14:.1f}" class="strong middle">{_esc(_value(h))}</text>')

    def _across(self, out, y0, bottom, pairs, other, scale, first, last, bars):
        names = {at: _cut(n, min(190, _W * 0.35)) for at, n in other}
        side = 20 + max([_width(n) for n in names.values()] + [0]) + 10
        y1 = bottom - (44 if self._x else 26)
        few = sum(len(b['x']) for b in bars) <= 30 and not any(any(b['base']) for b in bars)
        x1 = _W - 20 - (max([_width(_value(v)) for b in bars for v in b['y'] if v is not None] + [0]) + 8 if few else 0)
        px = lambda v: side + min(1.0, max(0.0, scale(v))) * (x1 - side)
        turned = self._turned
        py = lambda y: y0 + (y - first) / (last - first) * (y1 - y0) if turned else y1 - (y - first) / (last - first) * (y1 - y0)
        for at, name in pairs: out.append(f'<line x1="{px(at):.1f}" x2="{px(at):.1f}" y1="{y0}" y2="{y1}" class="{"axis" if at == 0 else "grid"}"/><text x="{px(at):.1f}" y="{y1 + 17:.1f}" class="quiet middle">{_esc(name)}</text>')
        gap = (y1 - y0) / max(1e-9, last - first)
        every = max(1, _m.ceil(15 / max(gap, 0.1)))
        for i, (at, name) in enumerate(names.items()):
            if first <= at <= last and i % every == 0: out.append(f'<text x="{side - 10:.1f}" y="{py(at) + 4:.1f}" class="plain end">{_esc(name)}</text>')
        if self._x: out.append(f'<text x="{(side + x1) / 2:.1f}" y="{bottom - 8:.1f}" class="quiet middle">{_esc(_cut(self._x, x1 - side))}</text>')
        for m in bars:
            for y, v, b in zip(m['x'], m['y'], m['base']):
                if y is None or v is None: continue
                size = max(1.0, min(m['width'] * gap - 2, 24))
                a, z = sorted((px(b), px(b + v)))
                out.append(_bar(a + (2 if b else 0), py(y) - size / 2, max(0.0, z - a - (2 if b else 0)), size, _fill(m['color']), side='left' if v < 0 else 'right', square=any(any(o['base']) for o in bars)))
                outside = v < 0 and a - 8 - _width(_value(v)) > side
                if few: out.append(f'<text x="{a - 6 if outside else z + 6:.1f}" y="{py(y) + 4:.1f}" class="strong{" end" if outside else ""}">{_esc(_value(v))}</text>')

    def _pie(self, m, y0, y1):
        parts = sorted(zip(m['y'], m['x']), key=lambda p: -p[0]) if len(m['x']) > 8 else list(zip(m['y'], m['x']))
        if len(parts) > 8: parts = parts[:7] + [(sum(v for v, _ in parts[7:]), 'Other')]
        whole, radius = sum(v for v, _ in parts), min((y1 - y0) / 2, 150, _W * 0.23)
        cx, cy, angle, out = 30 + radius, (y0 + y1) / 2, -_m.pi / 2, []
        for i, (v, _) in enumerate(parts):
            turn = v / whole * 2 * _m.pi
            if v >= whole * 0.99999: out.append(f'<circle cx="{cx:.1f}" cy="{cy:.1f}" r="{radius:.1f}" {_fill(i)}/>')
            elif v > 0: out.append(f'<path d="M{cx:.1f} {cy:.1f} L{cx + radius * _m.cos(angle):.2f} {cy + radius * _m.sin(angle):.2f} A{radius:.1f} {radius:.1f} 0 {int(turn > _m.pi)} 1 {cx + radius * _m.cos(angle + turn):.2f} {cy + radius * _m.sin(angle + turn):.2f} Z" {_fill(i)} class="ring"/>')
            angle += turn
        left, y = cx + radius + _W * 0.05, cy - len(parts) * 13 + 17
        for i, (v, name) in enumerate(parts):
            out.append(f'<rect x="{left:.1f}" y="{y - 10:.1f}" width="10" height="10" rx="3" {_fill(i)}/><text x="{left + 18:.1f}" y="{y:.1f}" class="plain"><tspan class="strong">{v / whole:.0%}</tspan> {_esc(_cut(name, _W - left - 80))}</text>')
            y += 26
        return out


class _Spines:
    def __getitem__(self, _): return _Made()
    def values(self): return []


def _thin(run):
    """A line with more points than the picture has room for: the lowest and the highest of each half pixel, which looks the same."""
    if len(run) <= 4 * _W: return run
    columns = {}
    for at, point in enumerate(run): columns.setdefault(int(point[0] * 2), []).append((point[1], at))
    kept = {0, len(run) - 1}
    for column in columns.values(): kept |= {min(column)[1], max(column)[1]}
    return [run[at] for at in sorted(kept)]


def _bar(x, y, width, height, paint, down=False, side=None, square=False):
    """Round where the data ends, square where it begins."""
    height, width = max(0.0, height), max(0.0, width)
    r = 0 if square else min(4, width / 2 if side is None else width, height if side is None else height / 2)
    if r < 1: return f'<rect x="{x:.1f}" y="{y:.1f}" width="{width:.1f}" height="{height:.1f}" {paint}/>'
    a, b, c, d = x, y, x + width, y + height
    corners = {None: (0, 0, r, r) if down else (r, r, 0, 0), 'right': (0, r, r, 0), 'left': (r, 0, 0, r)}[side]
    tl, tr, br, bl = corners
    return f'<path d="M{a + tl:.1f} {b:.1f} L{c - tr:.1f} {b:.1f} Q{c:.1f} {b:.1f} {c:.1f} {b + tr:.1f} L{c:.1f} {d - br:.1f} Q{c:.1f} {d:.1f} {c - br:.1f} {d:.1f} L{a + bl:.1f} {d:.1f} Q{a:.1f} {d:.1f} {a:.1f} {d - bl:.1f} L{a:.1f} {b + tl:.1f} Q{a:.1f} {b:.1f} {a + tl:.1f} {b:.1f} Z" {paint}/>'


def _fill(color): return f'fill="{color}"' if isinstance(color, str) else 'fill="var(--ink)"' if color is None else f'fill="var(--c{color})"'
def _stroke(color): return _fill(color).replace('fill', 'stroke', 1)


class Figure:
    def __init__(self, figsize=None):
        self._axes, self._title, self._name = [], '', None
        self._size = figsize if isinstance(figsize, (list, tuple)) and len(figsize) == 2 and figsize[0] > 0 else (8, 4.5)

    def add_subplot(self, *_, **__):
        self._axes.append(Axes(self))
        return self._axes[-1]

    def suptitle(self, text, *_, **__): self._title = str(text)
    def savefig(self, name='chart', *_, **__): _save(self, name)
    def show(self, *_, **__): _save(self, None)
    def tight_layout(self, *_, **__): pass
    def autofmt_xdate(self, *_, **__): pass
    def subplots_adjust(self, *_, **__): pass
    def set_size_inches(self, w, h=None, **_): self._size = tuple(w) if h is None else (w, h)
    def legend(self, *_, **__): pass
    def colorbar(self, *_, **__): raise NotImplementedError(_missing('colorbar'))
    @property
    def axes(self): return list(self._axes)
    def gca(self): return self._axes[-1] if self._axes else self.add_subplot()
    def __getattr__(self, name):
        if name.startswith('_'): raise AttributeError(name)
        raise AttributeError(_missing(name))

    def _svg(self):
        axes = self._axes[:12]
        rows = max(1, getattr(self, '_rows', len(axes)))
        each = min(560, max(240, round(_W * self._size[1] / self._size[0]) if len(axes) <= 1 else round(_W * self._size[1] / self._size[0] / rows)))
        across = [max(len(a._names or []), len(a._yticks[0]) if a._yticks else 0) * 26 + 90 for a in axes if a._has('barh')]
        each = min(900, max([each] + across))
        top, body = 34 if self._title and len(axes) > 1 else 0, []
        if self._title and len(axes) == 1 and not axes[0]._title: axes[0]._title = self._title
        elif top: body.append(f'<text x="20" y="26" class="title">{_esc(_cut(self._title, _W - 40, 15))}</text>')
        for a in axes:
            body += a._draw(top, each)
            top += each
        colors = lambda row: ''.join(f'--c{i}:{c};' for i, c in enumerate(row))
        names = [n for n in [self._title] + [a._title for a in axes] if n]
        return (f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {_W} {top}" width="{_W}" height="{top}" role="img"><title>{_esc(" - ".join(dict.fromkeys(names)) or "Chart")}</title><style>'
            f':root{{--paper:#ffffff;--ink:#191919;--soft:#666666;--hair:#e6e6e6;--base:#b8b8b8;{colors(_LIGHT)}}}@media (prefers-color-scheme:dark){{:root{{--paper:#191919;--ink:#efefef;--soft:#9c9c9c;--hair:#2e2e2e;--base:#5a5a5a;{colors(_DARK)}}}}}'
            'text{font:12px system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;fill:var(--ink)}.title{font-size:15px;font-weight:600}.quiet{fill:var(--soft)}.strong{font-weight:600}.end{text-anchor:end}.middle{text-anchor:middle}'
            '.grid{stroke:var(--hair)}.axis{stroke:var(--base)}.mark{stroke:var(--soft);stroke-width:1.5;stroke-dasharray:6 4}.ring{stroke:var(--paper);stroke-width:2;paint-order:stroke}.halo{stroke:var(--paper);stroke-width:4;paint-order:stroke;stroke-linejoin:round}</style>'
            f'<rect width="{_W}" height="{top}" fill="var(--paper)"/>{"".join(body)}</svg>')


import builtins as _b
from bisect import bisect_right as _bisect
builtins_range = _b.range
_figures, _saved = [], 0


def _missing(name): return f'This small matplotlib has no "{name}". It can draw: plot, bar, barh, scatter, hist, pie, fill_between, stackplot, axhline, axvline, text, and subplots of these'


def _save(figure, name):
    global _saved
    if not figure._axes or not any(a._marks or a._lines for a in figure._axes): return
    figure._done = True
    if hasattr(name, 'write'):
        data = figure._svg()
        try: name.write(data)
        except TypeError: name.write(data.encode())
        return
    if name is None and figure._name: return  # saved under its name already
    _saved += name is None
    stem = f'chart-{_saved}' if name is None else str(name).rsplit('.', 1)[0] if '.' in str(name).rsplit('/', 1)[-1] else str(name)
    figure._name = stem + '.svg'  # whatever kind was asked for
    with open(figure._name, 'w', encoding='utf-8') as out: out.write(figure._svg())
    import os
    global _W
    wide, _W = _W, 360  # once more for a phone, where the other would be too small to read
    try:
        narrow = os.path.join('/.narrow', figure._name.lstrip('/'))
        os.makedirs(os.path.dirname(narrow), exist_ok=True)
        with open(narrow, 'w', encoding='utf-8') as out: out.write(figure._svg())
    finally: _W = wide


def _finish():
    for figure in _figures:
        if not getattr(figure, '_done', False): _save(figure, None)


def figure(num=None, figsize=None, *_, **__):
    _figures.append(Figure(figsize))
    return _figures[-1]


def gcf(): return _figures[-1] if _figures and not getattr(_figures[-1], '_closed', False) else figure()
def gca(): return gcf().gca()


def subplots(nrows=1, ncols=1, figsize=None, squeeze=True, **_):
    made = figure(figsize=figsize)
    made._rows = nrows
    axes = [[made.add_subplot() for _ in _b.range(ncols)] for _ in _b.range(nrows)]
    if nrows == ncols == 1 and squeeze: return made, axes[0][0]
    return made, _Grid([a for row in axes for a in row]) if 1 in (nrows, ncols) and squeeze else _Grid([_Grid(row) for row in axes])


class _Grid(list):
    def flatten(self): return _Grid(a for row in self for a in (row if isinstance(row, list) else [row]))
    ravel = flatten
    @property
    def flat(self): return iter(self.flatten())
    def __getitem__(self, at): return list.__getitem__(list.__getitem__(self, at[0]), at[1]) if isinstance(at, tuple) else list.__getitem__(self, at)


def subplot(*_, **__):
    made = gcf()
    made._rows = len(made._axes) + 1
    return made.add_subplot()


def show(*_, **__):
    for made in _figures:
        if not getattr(made, '_closed', False): _save(made, None); made._closed = True


def savefig(name='chart', *_, **__): _save(gcf(), name)


def close(*_, **__):
    for made in _figures: made._closed = made._done = True


def clf(*_, **__): figure()
def cla(*_, **__): gca()._clear()
def tight_layout(*_, **__): pass
def subplots_adjust(*_, **__): pass
def ion(*_, **__): pass
def ioff(*_, **__): pass
def grid(*_, **__): pass
def axis(*_, **__): pass
def margins(*_, **__): pass
def tick_params(*_, **__): pass
def suptitle(text, *_, **__): gcf().suptitle(text)
def title(label, *_, **__): gca().set_title(label)
def xlabel(label, *_, **__): gca().set_xlabel(label)
def ylabel(label, *_, **__): gca().set_ylabel(label)
def xlim(*args, **more): gca().set_xlim(*args, **more)
def ylim(*args, **more): gca().set_ylim(*args, **more)
def yscale(value, **_): gca().set_yscale(value)
def xticks(ticks=None, labels=None, **_): return gca().set_xticks(ticks, labels) if ticks is not None else ([], [])
def yticks(ticks=None, labels=None, **_): return gca().set_yticks(ticks, labels) if ticks is not None else ([], [])


def _same(name):
    def call(*args, **more): return getattr(gca(), name)(*args, **more)
    call.__name__ = name
    return call


for _name in ('plot', 'bar', 'barh', 'scatter', 'hist', 'pie', 'fill_between', 'stackplot', 'axhline', 'axvline', 'text', 'annotate', 'legend', 'bar_label', 'twinx'): globals()[_name] = _same(_name)


def __getattr__(name):
    if name.startswith('__'): raise AttributeError(name)
    raise AttributeError(_missing(name))
