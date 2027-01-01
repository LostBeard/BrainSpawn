"""The part of the small numpy for random numbers. The same seed gives the same numbers each time, but not those of numpy."""
import math as _m, random as _r
import numpy as _n


class Generator:
    def __init__(self, seed=None): self._own = _r.Random(seed)

    def _many(self, one, size, kind=None):
        if size is None: return one()
        shape = (size,) if isinstance(size, int) else tuple(size)
        return _n.array([one() for _ in range(_m.prod(shape))], kind).reshape(shape)

    def _with(self, f, size, *given, kind=None):
        if all(_n._scalar(g) for g in given): return self._many(lambda: f(*given), size, kind)
        shape = _n._together(*[_n.asarray(g).shape for g in given]) if size is None else (size,) if isinstance(size, int) else tuple(size)
        return _n.array([f(*row) for row in zip(*[_n._expand(_n.asarray(g), shape) for g in given])], kind).reshape(shape)

    def seed(self, seed=None): self._own.seed(seed)
    def random(self, size=None): return self._many(self._own.random, size, float)
    random_sample = sample = ranf = random
    def rand(self, *shape): return self.random(shape or None)
    def randn(self, *shape): return self.normal(size=shape or None)
    def standard_normal(self, size=None): return self.normal(size=size)
    def uniform(self, low=0.0, high=1.0, size=None): return self._with(lambda a, b: a + (b - a) * self._own.random(), size, low, high, kind=float)
    def normal(self, loc=0.0, scale=1.0, size=None): return self._with(lambda a, b: self._own.gauss(a, b), size, loc, scale, kind=float)
    def lognormal(self, mean=0.0, sigma=1.0, size=None): return self._with(lambda a, b: _m.exp(self._own.gauss(a, b)), size, mean, sigma, kind=float)
    def exponential(self, scale=1.0, size=None): return self._with(lambda a: self._own.expovariate(1 / a), size, scale, kind=float)
    def gamma(self, shape, scale=1.0, size=None): return self._with(self._own.gammavariate, size, shape, scale, kind=float)
    def beta(self, a, b, size=None): return self._with(self._own.betavariate, size, a, b, kind=float)
    def triangular(self, left, mode, right, size=None): return self._with(lambda a, b, c: self._own.triangular(a, c, b), size, left, mode, right, kind=float)
    def binomial(self, n, p, size=None): return self._with(self._own.binomialvariate, size, n, p, kind=int)

    def poisson(self, lam=1.0, size=None):
        def one(lam):
            count, left = 0, float(lam)  # in parts, because exp(-800) is zero
            while left > 0:
                part, whole = min(left, 500.0), 1.0
                end = _m.exp(-part)
                while True:
                    whole *= self._own.random()
                    if whole <= end: break
                    count += 1
                left -= part
            return count
        return self._with(one, size, lam, kind=int)

    def randint(self, low, high=None, size=None, dtype=None):
        if high is None: low, high = 0, low
        return self._with(lambda a, b: self._own.randrange(int(a), int(b)), size, low, high, kind=int)

    def integers(self, low, high=None, size=None, dtype=None, endpoint=False):
        if high is None: low, high = 0, low
        return self.randint(low, high + 1 if endpoint else high, size)

    def choice(self, a, size=None, replace=True, p=None, **_):
        among = list(range(a)) if isinstance(a, int) else list(_n.asarray(a))
        if p is not None and abs(sum(p) - 1) > 1e-6: raise ValueError('probabilities do not sum to 1')
        if size is None: return self._own.choices(among, None if p is None else list(p))[0]
        shape = (size,) if isinstance(size, int) else tuple(size)
        count = _m.prod(shape)
        if replace: found = self._own.choices(among, None if p is None else list(p), k=count)
        else:
            if count > len(among): raise ValueError("Cannot take a larger sample than population when replace is False")
            if p is None: found = self._own.sample(among, count)
            else:
                found, left = [], [(v, float(w)) for v, w in zip(among, p)]
                for _ in range(count): at = self._own.choices(range(len(left)), [w for _, w in left])[0]; found.append(left.pop(at)[0])
        made = _n.array(found)
        return made.reshape(shape + made.shape[1:])

    def permutation(self, x):
        made = _n.arange(x) if isinstance(x, int) else _n.array(x)
        return made[self._own.sample(range(len(made)), len(made))]

    def shuffle(self, x):
        if isinstance(x, list): self._own.shuffle(x)
        else: x[...] = self.permutation(x)

    def __getattr__(self, name):
        if name.startswith('_'): raise AttributeError(name)
        raise AttributeError(_n._missing('random.' + name))


RandomState, _all = Generator, Generator()
def default_rng(seed=None): return Generator(seed)


def __getattr__(name):
    if name.startswith('__'): raise AttributeError(name)
    return getattr(_all, name)
