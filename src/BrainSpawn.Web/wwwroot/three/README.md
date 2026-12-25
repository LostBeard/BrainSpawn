# three.js

three.js r170 (MIT, see LICENSE), from `npm pack three@0.170.0`: `build/three.module.min.js`, and from `examples/jsm` only `loaders/GLTFLoader.js`, `utils/BufferGeometryUtils.js` and
`environments/RoomEnvironment.js`. The only change: `from 'three'` became the relative path of `three.module.min.js`, so that no import map is needed.

It is loaded when somebody opens the first 3D object. `Brain/ObjectScene.cs` uses it.
