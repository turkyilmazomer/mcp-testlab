/** MCP TestLab's mark: a shield with three connected nodes (servers, tools, the checks between them). */
export function Logo({ size = 24 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" aria-hidden="true" focusable="false">
      <path d="M12 1.75 3.5 5v6.2c0 5.2 3.6 9.6 8.5 11.05 4.9-1.45 8.5-5.85 8.5-11.05V5L12 1.75Z" fill="#4c55dc" />
      <path d="M12 1.75 3.5 5v6.2c0 5.2 3.6 9.6 8.5 11.05V1.75Z" fill="#5e67e6" />
      <path d="M8.3 9.2 12 7.1l3.7 2.1M8.3 9.2v4.2L12 15.6l3.7-2.2V9.2" fill="none" stroke="#ebedfe" strokeWidth="1.4" strokeLinejoin="round" />
      <circle cx="12" cy="7.1" r="1.5" fill="#ebedfe" />
      <circle cx="8.3" cy="13.4" r="1.5" fill="#ebedfe" />
      <circle cx="15.7" cy="13.4" r="1.5" fill="#ebedfe" />
    </svg>
  );
}
