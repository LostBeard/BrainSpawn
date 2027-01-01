"""The part of the small numpy for matrices."""
import math as _m
import numpy as _n


class LinAlgError(ValueError): pass


def _square(a):
    a = _n.asarray(a, float)
    if a.ndim != 2 or a.shape[0] != a.shape[1]: raise LinAlgError('Last 2 dimensions of the array must be square')
    return a.tolist()


def _solved(rows, right):
    """Gauss with the largest pivot. Gives back (the solutions, the determinant)."""
    n, rows, whole = len(rows), [r + list(b) for r, b in zip(rows, right)], 1.0
    for i in range(n):
        best = max(range(i, n), key=lambda r: abs(rows[r][i]))
        if rows[best][i] == 0: return None, 0.0
        if best != i: rows[i], rows[best], whole = rows[best], rows[i], -whole
        top = rows[i]
        whole *= top[i]
        for r in range(i + 1, n):
            f = rows[r][i] / top[i]
            if f: rows[r] = [v - f * t for v, t in zip(rows[r], top)]
    for i in range(n - 1, -1, -1):
        rows[i] = [v / rows[i][i] for v in rows[i]]
        for r in range(i):
            f = rows[r][i]
            if f: rows[r] = [v - f * t for v, t in zip(rows[r], rows[i])]
    return [r[n:] for r in rows], whole


def solve(a, b):
    b = _n.asarray(b, float)
    rows = _square(a)
    if len(rows) != b.shape[0]: raise ValueError('solve: a and b do not have the same number of rows')
    made, _ = _solved(rows, b.reshape(b.shape[0], -1).tolist())
    if made is None: raise LinAlgError('Singular matrix')
    return _n.array(made).reshape(b.shape)


def inv(a): return solve(a, _n.eye(len(a)))
def det(a): return _solved(_square(a), [[]] * len(a))[1]


def norm(x, ord=None, axis=None, **_):
    x = _n.asarray(x, float)
    if axis is not None:
        if ord not in (None, 2): raise NotImplementedError('This small numpy has norm with axis only for the length')
        return _n.sqrt(_n.sum(x * x, axis))
    values = [abs(v) for v in x.flat]
    if ord is None or ord == 'fro' or ord == 2 and x.ndim == 1: return _m.hypot(*values)
    if x.ndim == 1: return max(values) if ord == _n.inf else min(values) if ord == -_n.inf else float(sum(map(bool, values))) if ord == 0 else sum(v ** ord for v in values) ** (1 / ord)
    raise NotImplementedError('This small numpy has only the Frobenius norm for matrices')


def qr(a, **_):
    """Gram-Schmidt, each column twice, which keeps them at right angles."""
    columns, q, r = _n.asarray(a, float).T.tolist(), [], []
    if len(columns) > len(columns[0]): raise NotImplementedError('This small numpy needs at least as many rows as columns here')
    for n, c in enumerate(columns):
        own = [0.0] * len(columns)
        for _ in range(2):
            for i, other in enumerate(q):
                f = _m.fsum(x * y for x, y in zip(other, c))
                own[i] += f
                c = [x - f * y for x, y in zip(c, other)]
        long = _m.hypot(*c)
        own[n] = long
        r.append(own)
        q.append([x / long for x in c] if long > 1e-13 * (_m.hypot(*columns[n]) or 1) else None)
        if q[-1] is None: raise LinAlgError('The columns depend on each other')
    return _n.array(q).T.copy(), _n.array(r).T.copy()


def lstsq(a, b, rcond=None):
    a, b = _n.asarray(a, float), _n.asarray(b, float)
    q, r = qr(a)
    made = solve(r, q.T @ b)
    off = b - a @ made
    return made, _n.atleast_1d(_n.sum(off * off, 0)) if a.shape[0] > a.shape[1] else _n.array([], float), a.shape[1], None


def matrix_power(a, n):
    if n < 0: a, n = inv(a), -n
    a = _n.asarray(a)
    made = _n.eye(len(a), dtype=a.dtype)
    while n:
        if n & 1: made = made @ a
        a, n = a @ a, n >> 1
    return made


def eigh(a):
    """Jacobi, for symmetric matrices."""
    a = _square(a)
    n = len(a)
    if any(abs(a[i][j] - a[j][i]) > 1e-9 * (abs(a[i][j]) + 1e-300) + 1e-12 for i in range(n) for j in range(i)): raise NotImplementedError('This small numpy has eigenvalues only for symmetric matrices')
    v = _n.eye(n).tolist()
    for _ in range(100):
        if sum(a[i][j] ** 2 for i in range(n) for j in range(i)) <= 1e-30 * (sum(a[i][i] ** 2 for i in range(n)) + 1e-300): break
        for p in range(n):
            for q in range(p + 1, n):
                if a[p][q] == 0: continue
                t = (a[q][q] - a[p][p]) / (2 * a[p][q])
                t = (1 if t >= 0 else -1) / (abs(t) + _m.sqrt(t * t + 1))
                c = 1 / _m.sqrt(t * t + 1)
                s = t * c
                for k in range(n): a[k][p], a[k][q] = c * a[k][p] - s * a[k][q], s * a[k][p] + c * a[k][q]
                for k in range(n): a[p][k], a[q][k] = c * a[p][k] - s * a[q][k], s * a[p][k] + c * a[q][k]
                for k in range(n): v[k][p], v[k][q] = c * v[k][p] - s * v[k][q], s * v[k][p] + c * v[k][q]
    order = sorted(range(n), key=lambda i: a[i][i])
    return _n.array([a[i][i] for i in order]), _n.array([[row[i] for i in order] for row in v])


def eigvalsh(a): return eigh(a)[0]
eig, eigvals = eigh, eigvalsh


def __getattr__(name):
    if name.startswith('__'): raise AttributeError(name)
    raise AttributeError(_n._missing('linalg.' + name))
