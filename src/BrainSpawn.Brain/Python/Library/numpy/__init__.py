"""A small stand-in for numpy, made for BrainSpawn: plain Python, for the numbers of a small program.

It is not numpy and has nothing of its code. What it has works as numpy does, slices that share their numbers included. What it has not says so.
"""
import builtins as _b, math as _m, operator as _o
from itertools import product as _product

__version__ = '2 (small, BrainSpawn)'
pi, e, inf, nan, newaxis, euler_gamma = _m.pi, _m.e, _m.inf, _m.nan, None, 0.5772156649015329
_ORDER = 'bifco'


class dtype:
    def __init__(self, kind): self.kind = _kind(kind); self.name = {'b': 'bool', 'i': 'int64', 'f': 'float64', 'c': 'complex128', 'U': 'str', 'o': 'object'}[self.kind]
    def __repr__(self): return f"dtype('{self.name}')"
    def __str__(self): return self.name
    def __eq__(self, other):
        try: return self.kind == _kind(other)
        except TypeError: return False
    def __hash__(self): return hash(self.kind)


class _Type:
    def __init__(self, name, kind, make): self.__name__, self.kind, self._make = name, kind, make
    def __call__(self, value=0): return array(value, dtype=self) if isinstance(value, (ndarray, list, tuple)) else self._make(value)
    def __repr__(self): return f"<class 'numpy.{self.__name__}'>"
    def __instancecheck__(self, value): return isinstance(value, self._make)


int64, int32, int_, intp = (_Type(n, 'i', int) for n in ('int64', 'int32', 'int64', 'int64'))
float64, float32, float_, double = (_Type(n, 'f', float) for n in ('float64', 'float32', 'float64', 'float64'))
bool_, complex128, str_, object_ = _Type('bool', 'b', _b.bool), _Type('complex128', 'c', complex), _Type('str_', 'U', str), _Type('object_', 'o', lambda v: v)
integer, floating, number = int, float, (int, float, complex)


def _kind(of):
    if isinstance(of, (_Type, dtype)): return of.kind
    if of in (int, float, _b.bool, str, complex, object): return {int: 'i', float: 'f', _b.bool: 'b', str: 'U', complex: 'c', object: 'o'}[of]
    if isinstance(of, str):
        if of in ('b', 'i', 'f', 'c', 'U', 'o'): return of
        for name, kind in (('int64', 'i'), ('int32', 'i'), ('int', 'i'), ('i4', 'i'), ('i8', 'i'), ('float64', 'f'), ('float32', 'f'), ('float', 'f'), ('f4', 'f'), ('f8', 'f'), ('bool', 'b'), ('str', 'U'), ('object', 'o'), ('complex', 'c'), ('complex128', 'c')):
            if of.lstrip('<') == name: return kind
    raise TypeError(f'This small numpy has no type {of!r}. It has int, float, bool, complex and str')


def _whole(v):
    if isinstance(v, float) and not _m.isfinite(v): raise ValueError('cannot convert float NaN or infinity to integer')
    return int(v)


_CAST = {'b': _b.bool, 'i': _whole, 'f': lambda v: nan if v is None else float(v), 'c': complex, 'U': str, 'o': lambda v: v}


def _kind_of(values):
    kinds = set(map(type, values))
    if kinds <= {_b.bool}: return 'b' if kinds else 'f'
    if kinds <= {int, _b.bool}: return 'i'
    if kinds <= {float, int, _b.bool}: return 'f'
    if kinds <= {complex, float, int, _b.bool}: return 'c'
    if str in kinds and kinds <= {str, float, int, _b.bool}: return 'U'
    return 'o'


def _size(shape): return _m.prod(shape)


class ndarray:
    __slots__ = ('_data', '_at', 'shape', '_k')
    __array_priority__ = 1

    def __init__(self, data, shape, kind, at=None): self._data, self.shape, self._k, self._at = data, tuple(shape), kind, at

    def _flat(self): return self._data if self._at is None else [self._data[i] for i in self._at]
    def _places(self): return range_(len(self._data)) if self._at is None else self._at
    def _view(self, places, shape): return ndarray(self._data, shape, self._k, places if isinstance(places, list) else list(places))

    ndim = property(lambda self: len(self.shape))
    size = property(lambda self: _size(self.shape))
    dtype = property(lambda self: dtype(self._k))
    T = property(lambda self: self.transpose())
    flat = property(lambda self: iter(self._flat()))
    real = property(lambda self: _map(lambda v: v.real, self))
    imag = property(lambda self: _map(lambda v: v.imag, self))
    itemsize = property(lambda self: 8)
    nbytes = property(lambda self: 8 * self.size)

    def __len__(self):
        if not self.shape: raise TypeError('len() of unsized object')
        return self.shape[0]

    def __iter__(self):
        if not self.shape: raise TypeError('iteration over a 0-d array')
        return iter(list(self._flat())) if len(self.shape) == 1 else (self[i] for i in range_(self.shape[0]))

    def __bool__(self):
        if self.size != 1: raise ValueError('The truth value of an array with more than one element is ambiguous. Use a.any() or a.all()')
        return _b.bool(self._flat()[0])

    def item(self, *at):
        if at: return self._flat()[at[0]] if len(at) == 1 else self[at]
        if self.size != 1: raise ValueError('can only convert an array of size 1 to a Python scalar')
        return self._flat()[0]

    def __float__(self): return float(self.item())
    def __int__(self): return int(self.item())
    def __index__(self): return _o.index(self.item())
    def __hash__(self): raise TypeError("unhashable type: 'numpy.ndarray'")
    def __contains__(self, value): return value in self._flat()
    def __format__(self, how): return format(self.item(), how) if how and self.size == 1 else str(self) if not how else format(str(self), how)

    def tolist(self):
        def nest(values, shape): return values[0] if not shape else values if len(shape) == 1 else [nest(values[i * step:(i + 1) * step], shape[1:]) for step in [_size(shape[1:])] for i in range_(shape[0])]
        return nest(list(self._flat()), self.shape)

    def copy(self, *_, **__): return ndarray(list(self._flat()), self.shape, self._k)
    __copy__ = copy
    def __deepcopy__(self, _): return self.copy()
    def astype(self, kind, **_): return ndarray(list(map(_CAST[_kind(kind)], self._flat())), self.shape, _kind(kind))
    def fill(self, value): self[...] = value

    # Places: what is asked for of each axis, as the places in the data

    def _find(self, key):
        """(places, shape, whether they share the numbers of this array)"""
        key = key if isinstance(key, tuple) else (key,)
        key = tuple(array(k) if isinstance(k, (list, range_)) else k for k in key)
        places = self._places()
        if len(key) == 1 and isinstance(key[0], ndarray):
            k = key[0]
            if k._k == 'b' and k.ndim > 1:
                if k.shape != self.shape: raise IndexError(f'boolean index did not match indexed array: its shape is {k.shape}, and the array has {self.shape}')
                found = [p for p, yes in zip(places, k._flat()) if yes]
                return found, (len(found),), False
            if k._k != 'b' and k.ndim > 1:
                rest = self.shape[1:]
                step = _size(rest)
                return [places[i * step + j] for i in self._whole_places(k, 0) for j in range_(step)], k.shape + rest, False
        wide = _b.sum(k.ndim if isinstance(k, ndarray) and k._k == 'b' else 1 for k in key if k is not None and k is not Ellipsis)
        if wide > self.ndim: raise IndexError(f'too many indices for array: array is {self.ndim}-dimensional, but {wide} were indexed')
        if not _b.any(k is Ellipsis for k in key): key += (Ellipsis,)
        at = next(i for i, k in enumerate(key) if k is Ellipsis)
        key = key[:at] + (slice(None),) * (self.ndim - wide) + key[at + 1:]
        lists, shape, axis, fancy = [], [], 0, []
        for k in key:
            if k is None: shape.append(1); continue
            long = self.shape[axis]
            if isinstance(k, slice): chosen = range_(long)[k]; shape.append(len(chosen))
            elif isinstance(k, ndarray):
                if k.ndim != 1: raise NotImplementedError('This small numpy cannot index one axis with a table')
                if k._k == 'b' and len(k) != long: raise IndexError(f'boolean index did not match indexed array along axis {axis}; size of axis is {long} but size of corresponding boolean axis is {len(k)}')
                chosen = [i for i, yes in enumerate(k._flat()) if yes] if k._k == 'b' else self._whole_places(k, axis)
                fancy.append(len(lists)); shape.append(len(chosen))
            else:
                if isinstance(k, _b.bool) or not hasattr(k, '__index__'): raise IndexError('only integers, slices (`:`), ellipsis (`...`), numpy.newaxis (`None`) and integer or boolean arrays are valid indices')
                i = _o.index(k)
                if not -long <= i < long: raise IndexError(f'index {i} is out of bounds for axis {axis} with size {long}')
                chosen = [i % long]
            lists.append(chosen); axis += 1
        steps = [_size(self.shape[i + 1:]) for i in range_(self.ndim)]
        if len(fancy) > 1:
            if len(fancy) != len(lists): raise NotImplementedError('This small numpy can use several lists as an index only when each axis has one')
            most = _b.max(len(l) for l in lists)
            if _b.any(len(l) not in (1, most) for l in lists): raise IndexError('shape mismatch: indexing arrays could not be broadcast together')
            return [places[_b.sum(l[i if len(l) > 1 else 0] * s for l, s in zip(lists, steps))] for i in range_(most)], (most,), False
        if len(lists) == 1: return [places[i] for i in lists[0]], tuple(shape), not fancy
        found = [0]
        for chosen, step in zip(lists, steps): found = [f + i * step for f in found for i in chosen]
        return [places[f] for f in found], tuple(shape), not fancy

    def _whole_places(self, k, axis):
        if k.size and k._k != 'i': raise IndexError('arrays used as indices must be of integer (or boolean) type')
        long = self.shape[axis]
        for i in k._flat():
            if not -long <= i < long: raise IndexError(f'index {i} is out of bounds for axis {axis} with size {long}')
        return [int(i) % long for i in k._flat()]

    def __getitem__(self, key):
        if type(key) is int and len(self.shape) == 1:
            if not -self.shape[0] <= key < self.shape[0]: raise IndexError(f'index {key} is out of bounds for axis 0 with size {self.shape[0]}')
            return self._data[key if self._at is None else self._at[key]]
        places, shape, shares = self._find(key)
        keys = key if isinstance(key, tuple) else (key,)
        if not shape and not _b.any(k is Ellipsis for k in keys): return self._data[places[0]]
        return self._view(places, shape) if shares else ndarray([self._data[p] for p in places], shape, self._k)

    def __setitem__(self, key, value):
        places, shape, _ = self._find(key)
        cast = _CAST[self._k]
        if isinstance(value, (ndarray, list, tuple, range_)):
            value = asarray(value)
            while value.ndim > len(shape) and value.shape[0] == 1: value = value.reshape(value.shape[1:])
            try: new = _expand(value, shape)
            except ValueError: raise ValueError(f'could not broadcast input array from shape {_shown(value.shape)} into shape {_shown(shape)}') from None
            for p, v in zip(places, list(new)): self._data[p] = cast(v)
        else:
            value = cast(value)
            for p in places: self._data[p] = value

    def reshape(self, *shape, order='C'):
        if order != 'C': raise NotImplementedError("This small numpy has only order='C'")
        shape = list(shape[0]) if len(shape) == 1 and isinstance(shape[0], (tuple, list)) else list(shape)
        if shape.count(-1) == 1:
            rest = _b.abs(_size(shape))
            if rest and self.size % rest == 0: shape[shape.index(-1)] = self.size // rest
        if _b.any(n < 0 for n in shape) or _size(shape) != self.size: raise ValueError(f'cannot reshape array of size {self.size} into shape {_shown(shape)}')
        return ndarray(self._data, shape, self._k, self._at)

    def transpose(self, *axes):
        if len(axes) == 1 and isinstance(axes[0], (tuple, list)): axes = axes[0]
        axes = [_axis(a, self.ndim) for a in axes] or list(range_(self.ndim))[::-1]
        if self.ndim < 2: return self
        steps, places, found = [_size(self.shape[a + 1:]) for a in axes], self._places(), [0]
        for a, step in zip(axes, steps): found = [f + i * step for f in found for i in range_(self.shape[a])]
        return self._view([places[f] for f in found], [self.shape[a] for a in axes])

    def swapaxes(self, a, b):
        axes = list(range_(self.ndim)); axes[a], axes[b] = axes[b], axes[a]
        return self.transpose(axes)

    def ravel(self, *_, **__): return self.reshape(-1) if self.size else self.reshape(0)
    def flatten(self, *_, **__): return self.ravel().copy()
    def squeeze(self, axis=None): return self.reshape([n for i, n in enumerate(self.shape) if n != 1 or axis is not None and i != _axis(axis, self.ndim)])
    def sort(self, axis=-1, **_): self[...] = sort(self, axis)
    def tobytes(self): raise NotImplementedError(_missing('tobytes'))
    def __repr__(self):
        text = _print(self, ', ', 7)
        return f'array({text}{", dtype=object" if self._k == "o" else ""})'
    def __str__(self): return _print(self, ' ', 1)
    def __getattr__(self, name):
        if name.startswith('__'): raise AttributeError(name)
        raise AttributeError(_missing('ndarray.' + name))

    def __neg__(self): return _map(_o.neg, self)
    def __pos__(self): return self.copy()
    def __abs__(self): return _map(_b.abs, self)
    def __invert__(self): return _map(_o.not_, self, 'b') if self._k == 'b' else _map(_o.invert, self)


range_ = _b.range


def _shown(shape): return '(' + ','.join(map(str, shape)) + (',)' if len(shape) == 1 else ')')
def _missing(name): return f'This small numpy has no "{name}". Use what it has (arrays, sums, mean, std, sin, sort, where, random, linalg and such) or plain Python'


def __getattr__(name):
    if name.startswith('__'): raise AttributeError(name)
    if name in ('bool', 'int', 'float', 'str', 'object', 'complex'): return getattr(_b, name)
    raise AttributeError(_missing(name))


def _axis(axis, count):
    if not -count <= axis < count: raise ValueError(f'axis {axis} is out of bounds for array of dimension {count}')
    return axis % count


def array(of, dtype=None, copy=True, ndmin=0, **_):
    if isinstance(of, ndarray): made = of.copy() if dtype is None else of.astype(dtype)
    else:
        if hasattr(of, '__array__'): return array(of.__array__(), dtype)
        if not isinstance(of, (list, tuple, range_)) and hasattr(of, '__iter__') and not isinstance(of, (str, bytes, dict, set)) and hasattr(of, '__len__'): of = list(of)
        shape, values = [], [of]
        while values and _b.all(isinstance(v, (list, tuple, range_, ndarray)) for v in values):
            long = {len(v) if not isinstance(v, ndarray) or v.shape else -1 for v in values}
            if long == {-1}: values = [v.item() for v in values]; break
            if len(long) > 1: raise ValueError(f'setting an array element with a sequence. The requested array has an inhomogeneous shape after {len(shape)} dimensions. The detected shape was {_shown(shape)} + inhomogeneous part.')
            shape.append(long.pop())
            values = [x for v in values for x in v]
        if _b.any(isinstance(v, (list, tuple, ndarray)) for v in values): raise ValueError(f'setting an array element with a sequence. The requested array has an inhomogeneous shape after {len(shape)} dimensions. The detected shape was {_shown(shape)} + inhomogeneous part.')
        kind = _kind_of(values) if dtype is None else _kind(dtype)
        made = ndarray(list(map(_CAST[kind], values)) if kind != 'o' else values, shape, kind)
    return made.reshape((1,) * (ndmin - made.ndim) + made.shape) if ndmin > made.ndim else made


def asarray(of, dtype=None, **_): return of if isinstance(of, ndarray) and (dtype is None or _kind(dtype) == of._k) else array(of, dtype)
asanyarray = ascontiguousarray = asarray


def _expand(a, shape):
    """The values of an array as if it had that shape."""
    if a.shape == tuple(shape): return a._flat()
    own = (1,) * (len(shape) - a.ndim) + a.shape
    if a.ndim > len(shape) or _b.any(n not in (1, m) for n, m in zip(own, shape)): raise ValueError('operands could not be broadcast together')
    values = a._flat()
    if a.size == 1: return [values[0]] * _size(shape)
    found = [0]
    for i, (n, m) in enumerate(zip(own, shape)):
        step = _size(own[i + 1:]) if n > 1 else 0
        found = [f + j * step for f in found for j in range_(m)]
    return [values[f] for f in found]


def _together(*shapes):
    most = _b.max(map(len, shapes))
    made = []
    for sizes in zip(*[(1,) * (most - len(s)) + tuple(s) for s in shapes]):
        wide = {n for n in sizes if n != 1}
        if len(wide) > 1: raise ValueError('operands could not be broadcast together with shapes ' + ' '.join(map(_shown, shapes)))
        made.append(wide.pop() if wide else 1)
    return tuple(made)


def _map(f, a, kind=None):
    values = list(map(f, a._flat()))
    return ndarray(values, a.shape, kind or _kind_of(values) if values else kind or a._k)


def _scalar(v): return not isinstance(v, (ndarray, list, tuple, range_)) and not hasattr(v, '__array__')


def _two(f, a, b, kind=None):
    if _scalar(a) and _scalar(b): return f(a, b)
    a, b = asarray(a), asarray(b)
    if a.shape == b.shape: shape, values = a.shape, list(map(f, a._flat(), b._flat()))
    elif b.size == 1 and b.ndim <= a.ndim: shape, one = a.shape, b._flat()[0]; values = [f(v, one) for v in a._flat()]
    elif a.size == 1 and a.ndim <= b.ndim: shape, one = b.shape, a._flat()[0]; values = [f(one, v) for v in b._flat()]
    else: shape = _together(a.shape, b.shape); values = list(map(f, _expand(a, shape), _expand(b, shape)))
    if kind is None:
        kind = _kind_of(values) if values else _b.max(a._k, b._k, key='bifcUo'.index)
        if kind in 'bi' and 'f' in (a._k, b._k): kind = 'f'
        if kind == 'f': values = list(map(_CAST['f'], values))
    return ndarray(values, shape, kind)


def _safe(f, zero):
    def call(a, b):
        try: return f(a, b)
        except ZeroDivisionError: return zero(a, b)
        except OverflowError: return inf
    return call


def _by_zero(a, b): return nan if a == 0 or a != a else inf if (a > 0) == (_m.copysign(1, b) > 0) else -inf
def _power(a, b):
    if isinstance(a, int) and isinstance(b, int) and b < 0: raise ValueError('Integers to negative integer powers are not allowed.')
    if isinstance(a, float) and a < 0 and b != int(b): return nan
    return a ** b


_add = lambda a, b: a or b if type(a) is type(b) is _b.bool else a + b
_divide = _safe(_o.truediv, _by_zero)
_floor_divide = _safe(_o.floordiv, lambda a, b: 0 if isinstance(a, int) and isinstance(b, int) else _by_zero(a, b))
_mod = _safe(_o.mod, lambda a, b: 0 if isinstance(a, int) and isinstance(b, int) else nan)
_pow = _safe(_power, lambda a, b: inf)
_mul = lambda a, b: a and b if type(a) is type(b) is _b.bool else a * b


def _set_operators():
    for name, f in dict(add=_add, sub=_o.sub, mul=_mul, truediv=_divide, floordiv=_floor_divide, mod=_mod, pow=_pow).items():
        def one(self, other, f=f): return NotImplemented if other is None or isinstance(other, str) and self._k not in 'Uo' else _two(f, self, other)
        def turned(self, other, f=f): return NotImplemented if other is None else _two(f, other, self)
        def same(self, other, f=f):
            made = _two(f, self, other)
            if made.shape != self.shape: raise ValueError(f'non-broadcastable output operand with shape {_shown(self.shape)} doesn\'t match the broadcast shape {_shown(made.shape)}')
            if made._k != self._k and not (self._k == 'f' and made._k in 'bi') and self._k != 'o': raise TypeError(f"Cannot cast the result from dtype('{made.dtype}') to dtype('{self.dtype}'): use a = a + b, or an array of floats")
            self[...] = made
            return self
        setattr(ndarray, f'__{name}__', one); setattr(ndarray, f'__r{name}__', turned); setattr(ndarray, f'__i{name}__', same)
    for name in ('lt', 'le', 'gt', 'ge', 'eq', 'ne'):
        setattr(ndarray, f'__{name}__', lambda self, other, f=getattr(_o, name): _two(f, self, other, 'b'))
    for name in ('and', 'or', 'xor'):
        f = getattr(_o, name + '_' if name != 'xor' else name)
        setattr(ndarray, f'__{name}__', lambda self, other, f=f: _two(f, self, other)); setattr(ndarray, f'__r{name}__', lambda self, other, f=f: _two(f, other, self))
    ndarray.__matmul__ = lambda self, other: matmul(self, other)
    ndarray.__rmatmul__ = lambda self, other: matmul(other, self)
    ndarray.__divmod__ = lambda self, other: (self // other, self % other)


_set_operators()


# Each value by itself

def _each(f, kind=None):
    def call(x, *_, out=None, where=None, **__):
        if out is not None or where is not None: raise NotImplementedError('This small numpy knows neither out= nor where= here')
        return f(x) if _scalar(x) else _map(f, asarray(x), kind)
    return call


def _or(f, otherwise=lambda v: nan):
    def call(v):
        try: return f(v)
        except ValueError: return otherwise(v)
        except OverflowError: return inf
    return call


def _half(v, places=0): return v if isinstance(v, int) and places >= 0 else type(v)(_b.round(v, places)) if isinstance(v, (int, complex)) or _m.isfinite(v) else v


_log = lambda f: _or(f, lambda v: -inf if v == 0 else nan)
sqrt, cbrt, exp, expm1, log, log2, log10, log1p = (_each(f, 'f') for f in (_or(_m.sqrt), _m.cbrt, _or(_m.exp), _or(_m.expm1), _log(_m.log), _log(_m.log2), _log(_m.log10), _log(_m.log1p)))
sin, cos, tan, arcsin, arccos, arctan, sinh, cosh, tanh, arcsinh, arccosh, arctanh, degrees, radians = (_each(_or(f), 'f') for f in (_m.sin, _m.cos, _m.tan, _m.asin, _m.acos, _m.atan, _m.sinh, _m.cosh, _m.tanh, _m.asinh, _m.acosh, _m.atanh, _m.degrees, _m.radians))
rad2deg, deg2rad = degrees, radians
floor, ceil, trunc, rint = (_each(lambda v, f=f: float(f(v)) if _m.isfinite(v) else v, 'f') for f in (_m.floor, _m.ceil, _m.trunc, _b.round))
abs = absolute = fabs = _each(_b.abs)
sign, square, negative = _each(lambda v: v if v != v else type(v)((v > 0) - (v < 0))), _each(lambda v: v * v), _each(_o.neg)
isnan, isfinite, isinf = _each(lambda v: v != v, 'b'), _each(_m.isfinite, 'b'), _each(_m.isinf, 'b')
logical_not, reciprocal, exp2 = _each(_o.not_, 'b'), _each(lambda v: _divide(1, v)), _each(lambda v: 2.0 ** v, 'f')
def round(a, decimals=0): return _half(a, decimals) if _scalar(a) else _map(lambda v: _half(v, decimals), asarray(a), asarray(a)._k)
around = round_ = round
def nan_to_num(a, nan=0.0, **_): return _each(lambda v: nan if v != v else v)(a)


def _pair(f, kind=None):
    def call(a, b, *_, **__): return _two(f, a, b, kind)
    call.outer = lambda a, b: _two(f, asarray(a).reshape(asarray(a).shape + (1,) * asarray(b).ndim), b, kind)
    return call


add, subtract, multiply, divide, floor_divide, mod, power = (_pair(f) for f in (_add, _o.sub, _mul, _divide, _floor_divide, _mod, _pow))
true_divide, remainder = divide, mod
maximum, minimum = _pair(lambda a, b: a if a != a or a >= b else b), _pair(lambda a, b: a if a != a or a <= b else b)
arctan2, hypot, gcd, lcm = _pair(_m.atan2, 'f'), _pair(_m.hypot, 'f'), _pair(_m.gcd), _pair(_m.lcm)
greater, greater_equal, less, less_equal, equal, not_equal = (_pair(f, 'b') for f in (_o.gt, _o.ge, _o.lt, _o.le, _o.eq, _o.ne))
logical_and, logical_or, logical_xor = _pair(lambda a, b: _b.bool(a and b), 'b'), _pair(lambda a, b: _b.bool(a or b), 'b'), _pair(lambda a, b: _b.bool(a) != _b.bool(b), 'b')
def isclose(a, b, rtol=1e-5, atol=1e-8, **_): return _two(lambda x, y: x == y or _b.abs(x - y) <= atol + rtol * _b.abs(y), a, b, 'b')
def allclose(a, b, rtol=1e-5, atol=1e-8, **_): return _b.bool(all(isclose(a, b, rtol, atol)))
def array_equal(a, b): a, b = asarray(a), asarray(b); return a.shape == b.shape and a._flat() == b._flat()
def clip(a, a_min=None, a_max=None, **_): return _each(lambda v: a_min if a_min is not None and v < a_min else a_max if a_max is not None and v > a_max else v)(a)
def vectorize(f, **_): return lambda *a: _map(f, asarray(a[0])) if len(a) == 1 else _two(f, *a)
def where(condition, x=None, y=None):
    condition = asarray(condition)
    if x is None: return nonzero(condition)
    x, y = asarray(x), asarray(y)
    shape = _together(condition.shape, x.shape, y.shape)
    values = [a if c else b for c, a, b in zip(_expand(condition, shape), _expand(x, shape), _expand(y, shape))]
    kind = _b.max(x._k, y._k, key='bifcUo'.index)
    return ndarray(list(map(_CAST[kind], values)), shape, kind)


def nonzero(a):
    a = asarray(a)
    found = [i for i, v in enumerate(a._flat()) if v]
    return tuple(array([i // _size(a.shape[d + 1:]) % a.shape[d] for i in found], dtype=int) for d in range_(a.ndim))


def argwhere(a): return column_stack(nonzero(a))
def flatnonzero(a): return nonzero(asarray(a).ravel())[0]
def select(conditions, choices, default=0):
    made = full(asarray(conditions[0]).shape, default)
    for c, v in reversed(list(zip(conditions, choices))): made = where(c, v, made)
    return made


# Many values to one

def _rows(a, axis):
    """(the rows along an axis, the shape that is left)"""
    axis = _axis(axis, a.ndim)
    step, long, values = _size(a.shape[axis + 1:]), a.shape[axis], a._flat()
    return [values[o * step * long + i:(o * step * long + i) + step * long:step] for o in range_(_size(a.shape[:axis])) for i in range_(step)], a.shape[:axis] + a.shape[axis + 1:]


def _reduce(f, a, axis, keepdims=False, kind=None):
    a = asarray(a)
    if isinstance(axis, tuple):
        axes = [_axis(x, a.ndim) for x in axis]
        rest = [i for i in range_(a.ndim) if i not in axes]
        made = _reduce(f, a.transpose(rest + axes).reshape([a.shape[i] for i in rest] + [-1]), -1, False, kind)
        return made.reshape([1 if i in axes else n for i, n in enumerate(a.shape)]) if keepdims else made
    if axis is None:
        value = f(a._flat())
        return array(value).reshape((1,) * a.ndim) if keepdims else value
    rows, shape = _rows(a, axis)
    values = [f(r) for r in rows]
    if not shape and not keepdims: return values[0]
    if keepdims: shape = a.shape[:_axis(axis, a.ndim)] + (1,) + a.shape[_axis(axis, a.ndim) + 1:]
    return ndarray(values, shape, kind or _kind_of(values))


def _total(v): return _m.fsum(v) if _b.any(type(x) is float for x in v) and _b.all(map(_m.isfinite, v)) else _b.sum(v)
def _mean(v): return _total(v) / len(v) if v else nan
def _spread(ddof):
    def call(v):
        if len(v) <= ddof: return nan
        middle = _mean(v)
        return _total([_b.abs(x - middle) ** 2 for x in v]) / (len(v) - ddof)
    return call
def _nan_first(f):
    def call(v):
        if not v: raise ValueError('zero-size array to reduction operation has no identity')
        return next((x for x in v if x != x), None) if _b.any(x != x for x in v) else f(v)
    return call
def _between(q, v):
    v = sorted(v)
    if not v or v[-1] != v[-1]: return nan
    at = (len(v) - 1) * q
    low = int(at)
    return float(v[low] + (v[_b.min(low + 1, len(v) - 1)] - v[low]) * (at - low))


def sum(a, axis=None, dtype=None, keepdims=False, **_): return _reduce(_total, a if not hasattr(a, '__next__') else list(a), axis, keepdims)
def prod(a, axis=None, keepdims=False, **_): return _reduce(_m.prod, a, axis, keepdims)
def mean(a, axis=None, keepdims=False, **_): return _reduce(_mean, a, axis, keepdims)
def var(a, axis=None, ddof=0, keepdims=False, **_): return _reduce(_spread(ddof), a, axis, keepdims)
def std(a, axis=None, ddof=0, keepdims=False, **_): return _reduce(lambda v: _spread(ddof)(v) ** 0.5, a, axis, keepdims)
def min(a, axis=None, keepdims=False, **_): return _reduce(_nan_first(_b.min), a, axis, keepdims)
def max(a, axis=None, keepdims=False, **_): return _reduce(_nan_first(_b.max), a, axis, keepdims)
amin, amax = min, max
def ptp(a, axis=None): return max(a, axis) - min(a, axis)
def median(a, axis=None, keepdims=False, **_): return _reduce(lambda v: _between(0.5, v), a, axis, keepdims)
def quantile(a, q, axis=None, **_):
    if _b.any(not 0 <= x <= 1 for x in asarray(q).flat): raise ValueError('Quantiles must be in the range [0, 1]')
    return _reduce(lambda v: _between(q, v), a, axis) if _scalar(q) else array([quantile(a, x, axis) for x in q])
def percentile(a, q, axis=None, **_): return quantile(a, q / 100 if _scalar(q) else [x / 100 for x in q], axis)
def any(a, axis=None, **_): return _reduce(_b.any, a, axis)
def all(a, axis=None, **_): return _reduce(_b.all, a, axis)
def argmin(a, axis=None, **_): return _reduce(lambda v: v.index(_nan_first(_b.min)(v)), a, axis)
def argmax(a, axis=None, **_): return _reduce(lambda v: v.index(_nan_first(_b.max)(v)), a, axis)
def count_nonzero(a, axis=None, **_): return _reduce(lambda v: _b.sum(1 for x in v if x), a, axis)
def _numbers(f): return lambda a, axis=None, **more: _reduce(lambda v: f([x for x in v if x == x]), a, axis)
nansum, nanmean, nanmin, nanmax, nanmedian = _numbers(_total), _numbers(_mean), _numbers(_b.min), _numbers(_b.max), _numbers(lambda v: _between(0.5, v))
def nanstd(a, axis=None, ddof=0, **_): return _numbers(lambda v: _spread(ddof)(v) ** 0.5)(a, axis)
def average(a, axis=None, weights=None, **_):
    if weights is None: return mean(a, axis)
    weights = asarray(weights) if axis is None or asarray(a).ndim == 1 or asarray(weights).ndim > 1 else asarray(weights).reshape([-1 if i == _axis(axis, asarray(a).ndim) else 1 for i in range_(asarray(a).ndim)])
    return sum(asarray(a) * weights, axis) / (sum(weights) if axis is None or weights.size == _b.max(weights.shape) else sum(weights, axis))


# Along an axis, as many as before

def _along(f, a, axis, kind=None):
    a = asarray(a)
    if axis is None: a, axis = a.ravel(), 0
    axis = _axis(axis, a.ndim)
    rows, shape = _rows(a, axis)
    values = [f(r) for r in rows]
    long = len(values[0]) if values else a.shape[axis]
    flat = [v for r in values for v in r]
    made = ndarray(flat, shape + (long,), kind or _kind_of(flat) if flat else kind or a._k)
    order = list(range_(a.ndim - 1)); order.insert(axis, a.ndim - 1)
    return made.transpose(order).copy() if a.ndim > 1 else made


def _runs(f):
    def call(v):
        from itertools import accumulate
        return list(accumulate(v, f))
    return call


def cumsum(a, axis=None, **_): return _along(_runs(_o.add), a, axis)
def cumprod(a, axis=None, **_): return _along(_runs(_o.mul), a, axis)
def sort(a, axis=-1, **_): return _along(lambda v: sorted(v, key=lambda x: (x != x, x)), a, axis, asarray(a)._k)
def argsort(a, axis=-1, **_): return _along(lambda v: sorted(range_(len(v)), key=v.__getitem__), a, axis, 'i')
def diff(a, n=1, axis=-1, **_): return a if n == 0 else diff(_along(lambda v: [y - x for x, y in zip(v, v[1:])], a, axis, None), n - 1, axis)
def flip(a, axis=None): a = asarray(a); return a[tuple(slice(None, None, -1) if axis is None or i == _axis(axis, a.ndim) else slice(None) for i in range_(a.ndim))]
def flipud(a): return flip(a, 0)
def fliplr(a): return flip(a, 1)
def roll(a, shift, axis=None):
    a = asarray(a)
    turn = lambda v: v[-shift % len(v):] + v[:-shift % len(v)] if v else v
    return ndarray(turn(list(a._flat())), a.shape, a._k) if axis is None else _along(turn, a, axis, a._k)
def gradient(y, x=1.0):
    y = asarray(y)
    if y.ndim != 1: raise NotImplementedError('This small numpy has gradient only for one dimension')
    y, n = y._flat(), len(y)
    x = [i * x for i in range_(n)] if _scalar(x) else list(asarray(x)._flat())
    inner = lambda i, a, b: (a * a * y[i + 1] + (b * b - a * a) * y[i] - b * b * y[i - 1]) / (a * b * (a + b))
    return array([(y[1] - y[0]) / (x[1] - x[0])] + [inner(i, x[i] - x[i - 1], x[i + 1] - x[i]) for i in range_(1, n - 1)] + [(y[-1] - y[-2]) / (x[-1] - x[-2])], float)


# Made from nothing, and put together

def full(shape, fill_value, dtype=None, **_):
    shape = (shape,) if _scalar(shape) else tuple(shape)
    kind = _kind_of([fill_value]) if dtype is None else _kind(dtype)
    return ndarray([_CAST[kind](fill_value)] * _size(shape), shape, kind)
def zeros(shape, dtype=float, **_): return full(shape, '' if _kind(dtype) == 'U' else 0, dtype)
def ones(shape, dtype=float, **_): return full(shape, 1, dtype)
empty = zeros
def zeros_like(a, dtype=None, **_): a = asarray(a); return zeros(a.shape, dtype or a._k)
def ones_like(a, dtype=None, **_): a = asarray(a); return ones(a.shape, dtype or a._k)
def full_like(a, value, dtype=None, **_): a = asarray(a); return full(a.shape, value, dtype or a._k)
empty_like = zeros_like
def eye(n, m=None, k=0, dtype=float, **_): m = n if m is None else m; return array([[1 if j - i == k else 0 for j in range_(m)] for i in range_(n)], dtype)
def identity(n, dtype=float): return eye(n, dtype=dtype)
def diag(a, k=0):
    a = asarray(a)
    if a.ndim == 1: n = len(a) + _b.abs(k); return array([[a[_b.min(i, j)] if j - i == k else 0 for j in range_(n)] for i in range_(n)], a._k)
    return array([a[i, i + k] for i in range_(a.shape[0]) if 0 <= i + k < a.shape[1]], a._k)
def trace(a): return sum(diag(a))
def triu(a, k=0): a = asarray(a); return array([[v if j - i >= k else 0 for j, v in enumerate(r)] for i, r in enumerate(a.tolist())], a._k)
def tril(a, k=0): a = asarray(a); return array([[v if j - i <= k else 0 for j, v in enumerate(r)] for i, r in enumerate(a.tolist())], a._k)


def arange(start, stop=None, step=1, dtype=None):
    if stop is None: start, stop = 0, start
    if step == 0: raise ZeroDivisionError('division by zero')
    if _b.all(isinstance(v, int) for v in (start, stop, step)): values, kind = list(range_(start, stop, step)), 'i'
    else: values, kind = [start + i * step for i in range_(_b.max(0, _m.ceil((stop - start) / step)))], 'f'
    return array(values, kind if dtype is None else dtype)


def linspace(start, stop, num=50, endpoint=True, retstep=False, dtype=None, **_):
    parts = num - 1 if endpoint else num
    values = [start + (stop - start) * i / parts if parts else start for i in range_(num)]
    if endpoint and num > 1: values[-1] = stop
    made = array(values, dtype or float)
    return (made, (stop - start) / parts if parts else nan) if retstep else made


def logspace(start, stop, num=50, endpoint=True, base=10.0, **_): return power(float(base), linspace(start, stop, num, endpoint))
def geomspace(start, stop, num=50, **_): return array([start * (stop / start) ** (i / (num - 1)) for i in range_(num)], float)
def meshgrid(*xs, indexing='xy', **_):
    xs = [asarray(x).ravel() for x in xs]
    shape = [len(x) for x in xs]
    turned = indexing == 'xy' and len(xs) > 1
    if turned: shape[0], shape[1] = shape[1], shape[0]
    place = lambda i: {0: 1, 1: 0}.get(i, i) if turned else i
    return [ndarray(list(_expand(x.reshape([-1 if d == place(i) else 1 for d in range_(len(xs))]), shape)), shape, x._k) for i, x in enumerate(xs)]


def concatenate(arrays, axis=0, **_):
    arrays = [asarray(a) for a in arrays]
    if not arrays: raise ValueError('need at least one array to concatenate')
    if axis is None: arrays, axis = [a.ravel() for a in arrays], 0
    if not arrays[0].ndim: raise ValueError('zero-dimensional arrays cannot be concatenated')
    axis = _axis(axis, arrays[0].ndim)
    if len({a.shape[:axis] + a.shape[axis + 1:] for a in arrays}) > 1: raise ValueError('all the input array dimensions except for the concatenation axis must match exactly')
    kind = _b.max((a._k for a in arrays), key='bifcUo'.index)
    steps, flats = [_size(a.shape[axis:]) for a in arrays], [a._flat() for a in arrays]
    values = [_CAST[kind](v) for o in range_(_size(arrays[0].shape[:axis])) for f, s in zip(flats, steps) for v in f[o * s:(o + 1) * s]]
    return ndarray(values, arrays[0].shape[:axis] + (_b.sum(a.shape[axis] for a in arrays),) + arrays[0].shape[axis + 1:], kind)


def expand_dims(a, axis): a = asarray(a); at = _axis(axis, a.ndim + 1); return a.reshape(a.shape[:at] + (1,) + a.shape[at:])
def stack(arrays, axis=0, **_):
    arrays = [asarray(a) for a in arrays]
    if len({a.shape for a in arrays}) > 1: raise ValueError('all input arrays must have the same shape')
    return concatenate([expand_dims(a, axis) for a in arrays], axis)
def atleast_1d(a): a = asarray(a); return a if a.ndim else a.reshape(1)
def atleast_2d(a): a = asarray(a); return a if a.ndim > 1 else a.reshape(1, -1)
def vstack(arrays, **_): return concatenate([atleast_2d(a) for a in arrays])
row_stack = vstack
def hstack(arrays, **_): arrays = [atleast_1d(a) for a in arrays]; return concatenate(arrays, 0 if arrays[0].ndim == 1 else 1)
def column_stack(arrays): return concatenate([asarray(a).reshape(-1, 1) if asarray(a).ndim < 2 else asarray(a) for a in arrays], 1)
def append(a, values, axis=None): return concatenate([a, values], axis) if axis is not None else concatenate([asarray(a).ravel(), atleast_1d(values).ravel()])
def delete(a, at, axis=None):
    a = asarray(a) if axis is not None else asarray(a).ravel()
    gone = {i % a.shape[axis or 0] for i in atleast_1d(at).flat} if not isinstance(at, slice) else set(range_(a.shape[axis or 0])[at])
    return take(a, [i for i in range_(a.shape[axis or 0]) if i not in gone], axis or 0)
def insert(a, at, values):
    made = asarray(a).ravel().tolist(); made[at:at] = atleast_1d(values).tolist()
    return array(made)
def take(a, at, axis=None): a = asarray(a); return a.ravel()[at] if axis is None else a[(slice(None),) * _axis(axis, a.ndim) + (at,)]
def tile(a, reps):
    a, reps = asarray(a), (reps,) if _scalar(reps) else tuple(reps)
    a = a.reshape((1,) * (len(reps) - a.ndim) + a.shape)
    for axis, n in enumerate((1,) * (a.ndim - len(reps)) + reps): a = concatenate([a] * n, axis) if n != 1 else a
    return a.copy()
def repeat(a, repeats, axis=None): return _along(lambda v: [x for i, x in enumerate(v) for _ in range_(repeats if _scalar(repeats) else repeats[i])], a, axis)
def split(a, parts, axis=0):
    a = asarray(a)
    long = a.shape[axis]
    if _scalar(parts):
        if long % parts: raise ValueError('array split does not result in an equal division')
        parts = [long // parts * i for i in range_(1, parts)]
    edges = [0, *parts, long]
    return [a[(slice(None),) * axis + (slice(x, y),)] for x, y in zip(edges, edges[1:])]
def array_split(a, parts, axis=0):
    long = asarray(a).shape[axis]
    return split(a, [i * (long // parts) + _b.min(i, long % parts) for i in range_(1, parts)], axis)


def transpose(a, axes=None): return asarray(a).transpose(*(axes or ()))
def reshape(a, shape, **_): return asarray(a).reshape(shape)
def ravel(a, *_, **__): return asarray(a).ravel()
def squeeze(a, axis=None): return asarray(a).squeeze(axis)
def copy(a, **_): return array(a)
def shape(a): return asarray(a).shape
def size(a): return asarray(a).size
def ndim(a): return asarray(a).ndim
def isscalar(v): return _scalar(v)
def broadcast_to(a, shape): a = asarray(a); return ndarray(list(_expand(a, shape)), shape, a._k)


# Mathematics with many numbers

def _products(x, y): return _total([a * b for a, b in zip(x, y)])


def matmul(a, b):
    a, b = asarray(a), asarray(b)
    if not a.ndim or not b.ndim: raise ValueError('matmul: Input operand does not have enough dimensions')
    if a.ndim > 2 or b.ndim > 2: raise NotImplementedError('This small numpy multiplies only vectors and matrices')
    if a.shape[-1] != b.shape[0]: raise ValueError(f'shapes {_shown(a.shape)} and {_shown(b.shape)} not aligned: {a.shape[-1]} (dim {a.ndim - 1}) != {b.shape[0]} (dim 0)')
    left, right = a.reshape(-1, a.shape[-1]).tolist(), (b.reshape(b.shape[0], -1).T).tolist()
    values = [_products(r, c) for r in left for c in right]
    shape = a.shape[:-1] + b.shape[1:]
    return ndarray(values, shape, _kind_of(values)) if shape else values[0]


def dot(a, b): return _two(_mul, a, b) if _scalar(a) or _scalar(b) else matmul(a, b)
def vdot(a, b): return dot(ravel(a), ravel(b))
inner = dot
def outer(a, b): return asarray(a).reshape(-1, 1) * asarray(b).reshape(1, -1)
def cross(a, b):
    a, b = asarray(a).tolist(), asarray(b).tolist()
    if len(a) != 3 or len(b) != 3: raise NotImplementedError('This small numpy has cross only for two vectors of three numbers')
    return array([a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]])
def convolve(a, v, mode='full'):
    a, v = asarray(a).tolist(), asarray(v).tolist()
    if len(v) > len(a): a, v = v, a
    n, k = len(a), len(v)
    every = [_total([a[i - j] * v[j] for j in range_(k) if 0 <= i - j < n]) for i in range_(n + k - 1)]
    return array(every if mode == 'full' else every[(k - 1) // 2:(k - 1) // 2 + n] if mode == 'same' else every[k - 1:n])
def cov(m, y=None, rowvar=True, ddof=1, **_):
    rows = [asarray(m), asarray(y)] if y is not None else [asarray(m)] if asarray(m).ndim == 1 else list(asarray(m) if rowvar else asarray(m).T)
    off = [(r - mean(r)).tolist() for r in rows]
    made = [[_products(a, b) / (len(a) - ddof) for b in off] for a in off]
    return array(made) if len(made) > 1 else array(made[0][0])
def corrcoef(x, y=None, rowvar=True, **_):
    c = atleast_2d(cov(x, y, rowvar))
    made = [[_divide(c[i, j], (c[i, i] * c[j, j]) ** 0.5) if i != j else 1.0 for j in range_(len(c))] for i in range_(len(c))]
    return array(made) if len(made) > 1 else 1.0


def polyval(p, x):
    made = 0 if _scalar(x) else zeros_like(x, float)
    for c in asarray(p).flat: made = made * asarray(x) + c if not _scalar(x) else made * x + c
    return made


def polyfit(x, y, deg, **_):
    from .linalg import lstsq
    x, y = asarray(x, float), asarray(y, float)
    if len(x) != len(y): raise TypeError('expected x and y to have same length')
    middle, wide = float(mean(x)), float(max(abs(x - mean(x)))) or 1.0  # near zero the powers stay apart
    near = lstsq(array([[((v - middle) / wide) ** (deg - i) for i in range_(deg + 1)] for v in x]), y)[0].tolist()
    made = [0.0]
    for c in near:  # back to x itself
        grown = [v / wide for v in made] + [0.0]
        for i, v in enumerate(made): grown[i + 1] -= v * middle / wide
        grown[-1] += c
        made = grown
    return array(made[1:], float)


class poly1d:
    def __init__(self, c): self.coeffs = self.c = atleast_1d(c)
    order = property(lambda self: len(self.c) - 1)
    def __call__(self, x): return polyval(self.c, x)
    def __getitem__(self, power): return self.c[len(self.c) - 1 - power]
    def __iter__(self): return iter(self.c)
    def __len__(self): return self.order
    def deriv(self, m=1): return self if not m else poly1d([v * (self.order - i) for i, v in enumerate(self.c)][:-1] or [0]).deriv(m - 1)


def trapezoid(y, x=None, dx=1.0, **_):
    y = asarray(y).tolist()
    x = [i * dx for i in range_(len(y))] if x is None else asarray(x).tolist()
    return _total([(x[i + 1] - x[i]) * (y[i] + y[i + 1]) / 2 for i in range_(len(y) - 1)])
trapz = trapezoid


def interp(x, xp, fp, left=None, right=None):
    from bisect import bisect_right
    xs, ys = asarray(xp).tolist(), asarray(fp).tolist()
    def one(v):
        if v < xs[0]: return float(ys[0] if left is None else left)
        if v >= xs[-1]: return float(ys[-1] if right is None or v == xs[-1] else right)
        i = bisect_right(xs, v) - 1
        return ys[i] + (ys[i + 1] - ys[i]) * (v - xs[i]) / (xs[i + 1] - xs[i])
    return one(x) if _scalar(x) else _map(one, asarray(x), 'f')


def unique(a, return_index=False, return_inverse=False, return_counts=False, axis=None, **_):
    if axis is not None: raise NotImplementedError('This small numpy has unique only without axis')
    a = asarray(a)
    values, first, count = a._flat(), {}, {}
    for i, v in enumerate(values): first.setdefault(v, i); count[v] = count.get(v, 0) + 1
    found = sorted(first)
    made = [array(found, a._k)]
    if return_index: made.append(array([first[v] for v in found], int))
    if return_inverse: at = {v: i for i, v in enumerate(found)}; made.append(array([at[v] for v in values], int))
    if return_counts: made.append(array([count[v] for v in found], int))
    return made[0] if len(made) == 1 else tuple(made)


def isin(a, among, invert=False, **_): among = set(asarray(among).flat); return _map(lambda v: (v in among) != invert, asarray(a), 'b')
in1d = isin
def intersect1d(a, b, **_): return array(sorted(set(asarray(a).flat) & set(asarray(b).flat)))
def union1d(a, b): return unique(concatenate([ravel(a), ravel(b)]))
def setdiff1d(a, b, **_): return array(sorted(set(asarray(a).flat) - set(asarray(b).flat)), asarray(a)._k)
def searchsorted(a, v, side='left', **_):
    from bisect import bisect_left, bisect_right
    values, find = list(asarray(a).flat), bisect_left if side == 'left' else bisect_right
    return find(values, v) if _scalar(v) else _map(lambda x: find(values, x), asarray(v), 'i')
def digitize(x, bins, right=False):
    bins = asarray(bins)
    if len(bins) > 1 and bins[0] > bins[-1]: raise NotImplementedError('This small numpy has digitize only for growing bins')
    return searchsorted(bins, x, 'left' if right else 'right')
def bincount(x, weights=None, minlength=0):
    x = asarray(x).tolist()
    made = [0 if weights is None else 0.0] * _b.max(minlength, _b.max(x, default=-1) + 1)
    for i, v in enumerate(x): made[v] += 1 if weights is None else weights[i]
    return array(made, int if weights is None else float)
def histogram_bin_edges(a, bins=10, range=None):
    if not _scalar(bins): return asarray(bins)
    values = list(asarray(a).flat)
    if isinstance(bins, str): bins = _b.max(1, _m.ceil(_m.log2(len(values)) + 1))
    low, high = range or ((_b.min(values), _b.max(values)) if values else (0.0, 1.0))
    if low == high: low, high = low - 0.5, high + 0.5
    return linspace(low, high, bins + 1)
def histogram(a, bins=10, range=None, density=False, weights=None):
    from bisect import bisect_right
    edges, values = histogram_bin_edges(a, bins, range), list(asarray(a).flat)
    at, count = edges.tolist(), [0 if weights is None else 0.0] * (len(edges) - 1)
    for i, v in enumerate(values):
        if at[0] <= v <= at[-1]: count[_b.min(bisect_right(at, v) - 1, len(count) - 1)] += 1 if weights is None else weights[i]
    return (array([c / _b.sum(count) / (y - x) for c, x, y in zip(count, at, at[1:])]) if density else array(count)), edges


def apply_along_axis(f, axis, a, *args): rows, shape = _rows(asarray(a), axis); made = array([f(array(r), *args) for r in rows]); return made.reshape(shape + made.shape[1:]) if made.ndim == 1 or _axis(axis, asarray(a).ndim) == asarray(a).ndim - 1 else made.T
def fromiter(of, dtype=None, **_): return array(list(of), dtype)
def fromfunction(f, shape, dtype=float, **_): return f(*[array(g, dtype) for g in meshgrid(*[arange(n) for n in shape], indexing='ij')])
def ndenumerate(a): a = asarray(a); return zip(_product(*map(range_, a.shape)), a._flat())
def ndindex(*shape): return _product(*map(range_, shape[0] if len(shape) == 1 and isinstance(shape[0], tuple) else shape))
def seterr(**_): return {}
class errstate:
    def __init__(self, **_): pass
    def __enter__(self): return self
    def __exit__(self, *_): return False


for _name in ('sum', 'prod', 'mean', 'var', 'std', 'min', 'max', 'ptp', 'any', 'all', 'argmin', 'argmax', 'cumsum', 'cumprod', 'argsort', 'round', 'clip', 'dot', 'nonzero', 'repeat', 'take', 'trace', 'searchsorted'): setattr(ndarray, _name, globals()[_name])


# How it is printed

_how = dict(precision=8, suppress=False, threshold=1000, linewidth=75)
def set_printoptions(**more): _how.update({k: v for k, v in more.items() if k in _how and v is not None})
def array2string(a, separator=' ', **_): return _print(asarray(a), separator, 1)
def array_str(a, *_, **__): return str(a)
def array_repr(a, *_, **__): return repr(a)


def _texts(values):
    """Of floats, as numpy writes them: as many places as needed, one under the other."""
    good, places = [_b.abs(v) for v in values if v and _m.isfinite(v)], _how['precision']
    far = good and not _how['suppress'] and (_b.max(good) >= 1e8 or _b.min(good) < 1e-4 or _b.max(good) / _b.min(good) > 1000) or good and _b.max(good) >= 1e16
    def parts(v):
        if far:
            text = repr(float(f'{v:.{places}e}'))
            digits = ''.join(c for c in text.split('e')[0] if c.isdigit()).strip('0')
            return f'{v:.{_b.max(0, len(digits) - 1)}e}'
        text = f'{v:.{places}f}' if places else f'{v:.0f}.'
        short = repr(v)
        if 'e' not in short and len(short.split('.')[1]) <= places: text = short
        return text.rstrip('0')
    shown = [parts(v) if _m.isfinite(v) else None for v in values]
    if far:
        most = _b.max([len(s.split('e')[0].split('.')[1]) if '.' in s else 0 for s in shown if s is not None] + [1])
        shown = [None if s is None else f'{v:.{most}e}' for s, v in zip(shown, values)]
        after = 0
    else:
        after = _b.max([len(s.split('.')[1]) for s in shown if s is not None] + [0])
        shown = [None if s is None else s.split('.')[0] + '.' + s.split('.')[1].ljust(after) for s in shown]
    shown = [s if s is not None else 'nan' if v != v else 'inf' if v > 0 else '-inf' for s, v in zip(shown, values)]
    wide = _b.max(map(len, shown), default=0)
    return [s.rjust(wide) for s in shown]


def _print(a, between, indent):
    values = list(a._flat())
    if not a.size: return '[]'
    short = a.size > _how['threshold']
    kept = [[i for i in range_(n) if not short or n <= 6 or i < 3 or i >= n - 3] for n in a.shape]
    places = [0]
    for axis, chosen in enumerate(kept): places = [p + i * _size(a.shape[axis + 1:]) for p in places for i in chosen]
    seen = [values[p] for p in places]
    if a._k == 'f': texts = _texts(seen)
    else:
        texts = [repr(v) if a._k in 'Uo' else str(v) for v in seen]
        wide = _b.max(map(len, texts))
        if a._k not in 'Uo': texts = [t.rjust(wide) for t in texts]
    if not a.shape: return texts[0].strip()
    found = iter(texts)
    def rows(axis, depth):
        gap = short and a.shape[axis] > 6
        if axis == a.ndim - 1:
            lines, line = [], ''
            for n, i in enumerate(kept[axis]):
                for word in (['...'] if gap and n == 3 else []) + [next(found)]:
                    if line and depth + len(line) + len(between.rstrip()) + len(word) + (1 if between != ' ' else 0) > _how['linewidth'] - 1: lines.append(line.rstrip()); line = ''
                    line += word + between
            return '[' + ('\n' + ' ' * depth).join(lines + [line[:-len(between)]]) + ']'
        made = [rows(axis + 1, depth + 1) for _ in kept[axis]]
        if gap: made.insert(3, '...')
        return '[' + (between.rstrip() + '\n' * (a.ndim - axis - 1) + ' ' * depth).join(made) + ']'
    return rows(0, indent)


from . import linalg, random
