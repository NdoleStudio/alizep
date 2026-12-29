import { createReadStream } from "node:fs";
import { createInterface } from "node:readline";

export async function* records(path, reviver) {
  const input = createReadStream(path, { encoding: "utf8" });
  let number = 0;
  try {
    for await (const line of createInterface({ input, crlfDelay: Infinity })) {
      number++;
      let row;
      try {
        row = JSON.parse(line, reviver);
      } catch {
        throw new Error(`Invalid JSON record at line ${number}`);
      }
      yield row;
    }
  } finally {
    input.destroy();
  }
}
