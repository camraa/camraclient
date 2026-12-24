/* The program the test analyses: no symbol is kept (-s), as in most programs people study. */
#include <stdio.h>
#include <string.h>

__attribute__((noinline)) static unsigned crc(const unsigned char *p, unsigned n) {
	unsigned c = 0xffffffff;
	for (unsigned i = 0; i < n; i++) {
		c ^= p[i];
		for (int k = 0; k < 8; k++)
			c = (c >> 1) ^ (0xedb88320 & -(c & 1));
	}
	return ~c;
}

__attribute__((noinline)) static int check_packet(const unsigned char *packet, unsigned length) {
	unsigned size, expected;
	if (length < 12 || memcmp(packet, "CMC1", 4) != 0) {
		puts("bad signature");
		return 0;
	}
	memcpy(&size, packet + 4, 4);
	memcpy(&expected, packet + 8, 4);
	if (size > length - 12) {
		puts("bad size");
		return 0;
	}
	return crc(packet + 12, size) == expected;
}

int main(int argc, char **argv) {
	unsigned char buffer[4096];
	unsigned n = (unsigned)fread(buffer, 1, sizeof buffer, stdin);
	return check_packet(buffer, n) ? 0 : argc;
}
