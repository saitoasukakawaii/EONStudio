"""Compare exported double values against raw native rows without the Studio reader."""
import csv
import pathlib
import sys

root = pathlib.Path(sys.argv[1])


def read(path):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        return list(csv.DictReader(stream))


for periodic in (False, True):
    run = root / ('native-periodic' if periodic else 'native')
    out = run / 'output'
    axis = 'phase_s' if periodic else 'time_s'
    table = read(run / 'comparison.csv')
    assert table
    headers = list(table[0])
    assert len(headers) == 3 and headers[0] == axis
    expected = {}
    if periodic:
        for row in read(out / 'periodic_last.csv'):
            t = float(row[axis])
            assert t not in expected
            expected[t] = {f'p_EON_J{j} [Pa]': float(row[f'p_EON_J{j}']) for j in (1, 2)}
    else:
        for row in read(out / 'interfaces.csv'):
            group = expected.setdefault(float(row[axis]), {})
            key = row['junction'] + ' · P [Pa]'
            assert key not in group
            group[key] = float(row['pressure_pa'])
    assert [float(row[axis]) for row in table] == sorted(expected)
    for row in table:
        assert {h: float(row[h]) for h in headers[1:]} == expected[float(row[axis])]
    print(f'{run.name}: {len(table)} rows, both exported pressure traces exactly match raw CSV')

    # Independently read the final native frame and check displayed units and orientation.
    import math
    if periodic:
        last = read(out / 'periodic_last.csv')[-1]
        labels = {r['channel']: r for r in read(out / 'periodic_labels.csv')}
    else:
        fields = read(out / 'fields.csv')
        final = [r for r in fields if r['time_s'] == fields[-1]['time_s']]
        assert len(final) == 20
    for key, field, scale, unit in [('p', 'pressure_pa', 1 / 133.322387415, 'mmHg'),
                                    ('a', 'area_m2', 1e6, 'mm²'), ('q', 'flow_m3_s', 1e6, 'mL/s')]:
        profile = read(run / f'profile-{key}.csv')
        assert len(profile) == 20
        for i, row in enumerate(profile):
            x, y = row.keys()
            assert x == 'x_mm' and y.startswith('D2 · aorta ') and y.endswith(f' [{unit}]')
            value = float(last[f'd2_aorta_{key}_{i}'] if periodic else final[i][field])
            source = labels[f'd2_aorta_{key}_{i}'] if periodic else final[i]
            assert int(source['cell']) == i and source['domain'] == '2'
            assert source['object' if periodic else 'vessel'] == 'aorta'
            distance = float(source['x_m']) * 1000
            assert math.isclose(float(row[x]), distance, rel_tol=1e-14)
            assert math.isclose(float(row[y]), value * scale, rel_tol=1e-14)
    print(f'{run.name}: verified pressure, signed flow and area along all 20 cells')

    # Reconstruct a fixed-cell waveform from the raw rows, independently of Studio.
    for key, field, scale in [('p', 'pressure_pa', 133.322387415),
                              ('a', 'area_m2', 1e-6), ('q', 'flow_m3_s', 1e-6)]:
        probe = read(run / f'probe-{key}.csv')
        if periodic:
            source = read(out / 'periodic_last.csv')
            value = f'd2_aorta_{key}_7'
        else:
            source = [row for row in fields if row['cell'] == '7']
            value = field
        assert len(probe) == len(source) == (16 if periodic else 21)
        for sample, raw in zip(probe, source):
            x, y = sample.keys()
            assert x == axis and y.startswith('D2 · aorta cell 7 [')
            assert float(sample[x]) == float(raw[x])
            assert math.isclose(float(sample[y])*scale, float(raw[value]), rel_tol=1e-13)
        if key == 'p':
            times = [float(r[axis]) for r in source[1:-1]]
            p = [float(r[value])/scale for r in source[1:-1]]
            stats, = read(run / 'measurement.csv')
            assert stats['unit'] == 'mmHg' and int(stats['count']) == len(p)
            expected_stats = {'A_'+axis: times[0], 'B_'+axis: times[-1], 'delta_s': times[-1]-times[0],
                              'A_value': p[0], 'B_value': p[-1], 'delta_value': p[-1]-p[0],
                              'sample_mean': math.fsum(p)/len(p), 'peak_to_peak': max(p)-min(p),
                              'min': min(p), 'max': max(p), 'min_'+axis: times[p.index(min(p))],
                              'max_'+axis: times[p.index(max(p))]}
            for name, expected_value in expected_stats.items():
                assert math.isclose(float(stats[name]), expected_value, rel_tol=1e-12, abs_tol=1e-12), name
    print(f'{run.name}: verified cell 7 at every time and all pressure cursor statistics')

    # Independent reconstruction from native fields. No Studio wave kernels.
    waves = read(run / 'waves.csv')
    if periodic:
        native = read(out / 'periodic_last.csv')
        p, q, a = [[float(r[f'd2_aorta_{k}_7']) for r in native] for k in ('p', 'q', 'a')]
        assert all(row['c_source'] == 'manual' and not row['pwv_m_s'] for row in waves)
        c = 6.0
    else:
        native = fields[7::20]
        p, q, a = [[float(r[k]) for r in native] for k in ('pressure_pa', 'flow_m3_s', 'area_m2')]
        from statistics import linear_regression, mean
        slope = linear_regression(a, p).slope
        c = math.sqrt(mean(a)*slope/1060)
        assert all(row['c_source'] == 'PA_fit' for row in waves)

        def foot(cell):
            records = fields[cell::20]
            x = [float(r['time_s']) for r in records]
            y = [float(r['pressure_pa']) for r in records]
            gradients = [(v-u)/(s-r) for u, v, r, s in zip(y, y[1:], x, x[1:])]
            j = gradients.index(max(gradients))
            return x[j]+(min(y[:j+1])-y[j])/gradients[j]
        travel = (float(fields[7]['x_m'])-float(fields[3]['x_m']))/(foot(7)-foot(3))
        assert math.isclose(float(waves[0]['pwv_m_s']), travel, rel_tol=1e-12)
    assert len(waves) == len(native)
    u = [flow/area for flow, area in zip(q, a)]
    z = c*1060
    for i, (r, raw) in enumerate(zip(waves, native)):
        assert None not in r and all(val is not None for val in r.values())
        assert float(r[axis]) == float(raw[axis]) and float(r['rho_kg_m3']) == 1060
        assert math.isclose(float(r['c_m_s']), c, rel_tol=1e-12)
        assert [float(r[name]) for name in ('pressure_pa','flow_m3_s','area_m2')] == [p[i],q[i],a[i]]
        pf, pb, uf, ub = (float(r[k]) for k in ('dp_f_pa','dp_b_pa','du_f_m_s','du_b_m_s'))
        assert abs(pf+pb-(p[i]-p[0])) < 1e-10 and abs(uf+ub-(u[i]-u[0])) < 1e-12
        assert abs(pf-z*uf)<1e-9 and abs(pb+z*ub)<1e-9
        if i == 0:
            assert not any(r[k] for k in ('dt_s','dI_W_m2','dI_f_W_m2','dI_b_W_m2'))
            continue
        net, fwd, back = (float(r[k]) for k in ('dI_W_m2','dI_f_W_m2','dI_b_W_m2'))
        assert math.isclose(float(r['dt_s']), float(raw[axis])-float(native[i-1][axis]), rel_tol=1e-13)
        assert fwd >= 0 and back <= 0
        dp, du = p[i]-p[i-1], u[i]-u[i-1]
        assert math.isclose(net, dp*du, rel_tol=1e-12, abs_tol=1e-25)
        assert math.isclose(fwd+back, net, rel_tol=1e-10, abs_tol=max(1e-26,1e-13*(fwd-back)))
        assert math.isclose(fwd-back, .5*(dp*dp/z+z*du*du), rel_tol=1e-11, abs_tol=1e-26)
    print(f'{run.name}: {len(waves)-1} intervals, separation and intensity balances verified')
