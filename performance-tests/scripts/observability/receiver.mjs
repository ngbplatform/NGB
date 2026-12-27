// Private HTTP/protobuf relay. Retain only counts, never span attributes or bodies.
import { createServer } from 'node:http';
import { readFileSync, renameSync, writeFileSync } from 'node:fs';
import { setTimeout as delay } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';
import { gunzipSync } from 'node:zlib';

function* messages(buffer, fields) {
  let offset = 0;
  function integer() {
    let value = 0;
    for (let shift = 0; shift < 70 && offset < buffer.length; shift += 7) {
      const byte = buffer[offset++];
      value += (byte & 127) * 2 ** shift;
      if (byte < 128) return value;
    }
    throw new Error('Invalid protobuf integer');
  }

  while (offset < buffer.length) {
    const tag = integer();
    const wire = tag & 7;
    if (wire === 2) {
      const size = integer();
      const start = offset;
      offset += size;
      if (offset > buffer.length) throw new Error('Short protobuf message');
      if (fields.includes(tag >>> 3)) yield buffer.subarray(start, offset);
    } else if (wire === 0) {
      integer();
    } else if (wire === 1 || wire === 5) {
      offset += wire === 1 ? 8 : 4;
    } else {
      throw new Error('Unknown wire type');
    }
  }
}

export function countSignals(body, signal) {
  let count = 0;
  for (const resource of messages(body, [1])) {
    for (const scope of messages(resource, [2])) {
      for (const item of messages(scope, [2])) {
        if (signal === 'traces') {
          count++;
        } else {
          // Gauge, Sum, Histogram, ExponentialHistogram and Summary all use field 1 for points.
          for (const series of messages(item, [5, 7, 9, 10, 11])) {
            for (const point of messages(series, [1])) count++;
          }
        }
      }
    }
  }
  return count;
}

function start() {
  const totals = {};
  const publish = () => {
    writeFileSync('/control/stats.tmp', JSON.stringify({ at: Date.now(), totals }));
    renameSync('/control/stats.tmp', '/control/stats.json');
  };
  setInterval(publish, 1000);
  publish();
  createServer(async (request, response) => {
    const signal = request.url.split('/').at(-1);
    if (request.method !== 'POST' || !['/v1/metrics', '/v1/traces'].includes(request.url)) {
      response.writeHead(404).end();
      return;
    }

    const phase = readFileSync('/control/phase', 'utf8').trim();
    const key = phase + '/' + signal;
    const record = totals[key] ??= { requests: 0, bytes: 0, received: 0, forwarded: 0, errors: 0 };
    record.requests++;
    try {
      const chunks = [];
      for await (const chunk of request) {
        record.bytes += chunk.length;
        chunks.push(chunk);
      }
      const body = Buffer.concat(chunks);
      const gzip = request.headers['content-encoding'] === 'gzip';
      const count = countSignals(gzip ? gunzipSync(body) : body, signal);
      record.received += count;
      if (phase === 'offline') {
        record.errors++;
        response.destroy();
        return;
      }
      if (phase === 'slow') await delay(4000);
      const upstream = await fetch('http://ngb.pm.grafana:4318' + request.url, {
        method: 'POST', body, signal: AbortSignal.timeout(10000), redirect: 'error',
        headers: { 'content-type': 'application/x-protobuf', ...(gzip ? { 'content-encoding': 'gzip' } : {}) },
      });
      const reply = Buffer.from(await upstream.arrayBuffer());
      record.lastStatus = upstream.status;
      // A protobuf response can contain an empty partial_success message.
      if (upstream.ok && (!reply.length || reply.equals(Buffer.from([10, 0])))) {
        record.forwarded += count;
      } else {
        record.errors++;
      }
      response.writeHead(upstream.status, { 'content-type': 'application/x-protobuf' }).end(reply);
    } catch {
      record.errors++;
      response.writeHead(503).end();
    }
  }).listen(4318);
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) start();
